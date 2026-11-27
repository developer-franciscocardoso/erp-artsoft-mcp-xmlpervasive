"""Portable installer and project registration; Python standard library only."""
import argparse
import datetime
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]


def default_data_dir():
    base = os.environ.get("LOCALAPPDATA")
    return (Path(base) if base else Path.home() / ".local" / "share") / "ServiceQueryEngine"


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path, value, backup=False):
    path.parent.mkdir(parents=True, exist_ok=True)
    if backup and path.exists():
        shutil.copy2(path, path.with_name(path.name + "." + uuid.uuid4().hex + ".bak"))
    temporary = path.with_name(path.name + "." + uuid.uuid4().hex + ".tmp")
    try:
        temporary.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")
        os.replace(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


def dotnet_path():
    candidates = []
    local = os.environ.get("LOCALAPPDATA")
    if local:
        candidates.append(str(Path(local) / "Microsoft" / "dotnet" / "dotnet.exe"))
    candidates.append(shutil.which("dotnet"))
    for candidate in candidates:
        if not candidate or not Path(candidate).is_file():
            continue
        result = subprocess.run([candidate, "--list-sdks"], capture_output=True,
                                text=True, timeout=30)
        if result.returncode == 0 and re.search(r"^10\.", result.stdout, re.M):
            return str(Path(candidate).resolve())
    raise ValueError("Install the .NET 10 SDK before running setup.")


def private_directory(path):
    if path.exists():
        return
    path.mkdir(parents=True, mode=0o700)
    if os.name == "nt":
        identity = subprocess.run(["whoami"], check=True, capture_output=True,
                                  text=True, timeout=15).stdout.strip()
        if not identity:
            raise ValueError("Could not identify the current Windows account.")
        subprocess.run(["icacls", str(path), "/inheritance:r", "/grant:r",
                        identity + ":(OI)(CI)F"], check=True,
                       capture_output=True, timeout=15)


def install(args):
    dotnet = dotnet_path()
    if args.with_odbc and os.name != "nt":
        raise ValueError("The bundled x86 Pervasive ODBC worker requires Windows.")
    codex = shutil.which("codex") if args.register_codex else None
    if args.register_codex and not codex:
        raise ValueError("Codex CLI is not available. Install without --register-codex.")
    data = args.data_dir.resolve()
    config = data / "settings.local.json"
    # Reject invalid existing settings before publishing or changing registration.
    if config.exists():
        read_json(config)
    release = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%d-%H%M%S-") + uuid.uuid4().hex[:8]
    private_directory(data)
    output = data / "server" / release
    command = [dotnet, "publish", str(ROOT / "src" / "ServiceQueryEngine"),
               "-c", "Release", "-p:RestoreLockedMode=true", "-o", str(output), "--nologo"]
    subprocess.run(command, check=True, cwd=ROOT)
    if args.with_odbc:
        subprocess.run([dotnet, "publish", str(ROOT / "src" / "ServiceQueryEngine.OdbcWorker"),
                        "-c", "Release", "-p:RestoreLockedMode=true", "-r", "win-x86",
                        "--self-contained", "true", "-o", str(output / "odbc-worker"),
                        "--nologo"], check=True, cwd=ROOT)
    dll = output / "ServiceQueryEngine.dll"
    if not dll.is_file():
        raise ValueError("Publication did not produce ServiceQueryEngine.dll.")
    if not config.exists():
        write_json(config, read_json(ROOT / "settings.example.json"))
    skill = args.codex_home.resolve() / "skills" / "service-query-engine"
    if skill.exists():
        backup = data / "skill-backups" / release
        shutil.copytree(skill, backup)
    shutil.copytree(ROOT / "skill" / "service-query-engine", skill, dirs_exist_ok=True)
    env = {"SQE_CONFIG": str(config), "SQE_DATABASE": str(data / "knowledge.db")}
    server = {"command": dotnet, "args": [str(dll)], "env": env}
    write_json(data / "mcp.json", {"mcpServers": {"service-query-engine": server}})
    write_json(data / "vscode.mcp.json", {"servers": {
        "service-query-engine": {"type": "stdio", **server}}})
    if args.register_codex:
        command = [codex, "mcp", "add", "service-query-engine"]
        for key, value in env.items():
            command.extend(["--env", key + "=" + value])
        command.extend(["--", dotnet, str(dll)])
        child_env = {**os.environ, "CODEX_HOME": str(args.codex_home.resolve())}
        subprocess.run(command, check=True, env=child_env)
    write_json(data / "installation.json", {"server": str(dll), "skill": str(skill)})
    print("Installed server:", dll)
    print("Installed skill:", skill)
    print("Client configuration:", data / "mcp.json")
    print("VS Code configuration:", data / "vscode.mcp.json")
    print("Existing settings and knowledge database were preserved.")


def register(args):
    if not re.fullmatch(r"[A-Za-z0-9_-]{1,64}", args.id):
        raise ValueError("Project id must contain 1-64 letters, digits, _ or -.")
    root = args.project_root.resolve(strict=True)
    if not root.is_dir():
        raise ValueError("Project root must be a directory.")
    project = {"root": str(root), "environment": args.environment}
    if args.adapter_executable:
        if not args.adapter_source:
            raise ValueError("Custom adapters require --adapter-source for change detection.")
        for file in args.adapter_source:
            if not (root / file).is_file():
                raise ValueError("Adapter source file does not exist: " + file)
        project.update(adapterExecutable=args.adapter_executable,
                       adapterArguments=args.adapter_argument,
                       adapterSourceFiles=args.adapter_source)
    else:
        if args.adapter_argument or args.adapter_source:
            raise ValueError("Adapter options require --adapter-executable.")
        if not (root / "bootstrap" / "app.php").is_file():
            raise ValueError("Use a custom adapter for projects without the built-in Laravel contract.")
        project["phpExecutable"] = args.php
        if args.default_company_config_key:
            project["defaultCompanyConfigKey"] = args.default_company_config_key
    config = args.data_dir.resolve() / "settings.local.json"
    settings = read_json(config)
    projects = settings.setdefault("projects", {})
    if args.id in projects and not args.replace:
        raise ValueError("Project already exists; use --replace to update it with a backup.")
    projects[args.id] = project
    write_json(config, settings, backup=True)
    print("Registered project:", args.id)
    print("Restart the MCP client. No company was selected and no ERP request was made.")


def parser():
    cli = argparse.ArgumentParser(description=__doc__)
    commands = cli.add_subparsers(dest="action", required=True)
    common = argparse.ArgumentParser(add_help=False)
    common.add_argument("--data-dir", type=Path, default=default_data_dir())
    add = commands.add_parser("install", parents=[common])
    add.add_argument("--codex-home", type=Path, default=Path(
        os.environ.get("CODEX_HOME", str(Path.home() / ".codex"))))
    add.add_argument("--with-odbc", action="store_true")
    add.add_argument("--register-codex", action="store_true")
    add.set_defaults(run=install)
    reg = commands.add_parser("register", parents=[common])
    reg.add_argument("--id", required=True)
    reg.add_argument("--project-root", type=Path, required=True)
    reg.add_argument("--environment", choices=("test", "production"), required=True)
    reg.add_argument("--php", default="php")
    reg.add_argument("--default-company-config-key")
    reg.add_argument("--adapter-executable")
    reg.add_argument("--adapter-argument", action="append", default=[])
    reg.add_argument("--adapter-source", action="append", default=[])
    reg.add_argument("--replace", action="store_true")
    reg.set_defaults(run=register)
    return cli


def main():
    args = parser().parse_args()
    try:
        args.run(args)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        print("Setup failed:", type(error).__name__, file=sys.stderr)
        if isinstance(error, ValueError):
            print(str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
