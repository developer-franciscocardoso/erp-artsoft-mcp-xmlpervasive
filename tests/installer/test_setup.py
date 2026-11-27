import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

SCRIPT = Path(__file__).resolve().parents[2] / "scripts" / "setup.py"
spec = importlib.util.spec_from_file_location("sqe_setup", SCRIPT)
setup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(setup)


class InstallerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="sqe setup ")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.data = self.root / "data"
        self.home = self.root / "codex"
        self.project = self.root / "project"
        (self.project / "bootstrap").mkdir(parents=True)
        (self.project / "bootstrap" / "app.php").write_text("<?php")
        self.data.mkdir()
        self.config = self.data / "settings.local.json"
        setup.write_json(self.config, {"mutationsEnabled": False, "projects": {},
                                       "custom": {"preserved": True}})

    def args(self, *extra):
        return setup.parser().parse_args(["register", "--data-dir", str(self.data),
            "--id", "demo", "--project-root", str(self.project),
            "--environment", "test", *extra])

    def test_registration_preserves_settings_and_creates_backup(self):
        before = self.config.read_bytes()
        setup.register(self.args())
        result = setup.read_json(self.config)
        self.assertEqual({"preserved": True}, result["custom"])
        self.assertFalse(result["mutationsEnabled"])
        self.assertEqual(str(self.project.resolve()), result["projects"]["demo"]["root"])
        self.assertNotIn("defaultCompanyConfigKey", result["projects"]["demo"])
        backups = list(self.data.glob("*.bak"))
        self.assertEqual(1, len(backups))
        self.assertEqual(before, backups[0].read_bytes())

    def test_duplicate_requires_explicit_replace(self):
        setup.register(self.args())
        before = self.config.read_bytes()
        with self.assertRaises(ValueError):
            setup.register(self.args())
        self.assertEqual(before, self.config.read_bytes())
        setup.register(self.args("--replace"))
        self.assertEqual(2, len(list(self.data.glob("*.bak"))))

    def test_custom_adapter_accepts_non_laravel_project(self):
        (self.project / "bootstrap" / "app.php").unlink()
        (self.project / "adapter.py").write_text("# fixture")
        setup.register(self.args("--adapter-executable", "python",
            "--adapter-argument", "adapter.py", "--adapter-source", "adapter.py"))
        result = setup.read_json(self.config)["projects"]["demo"]
        self.assertEqual(["adapter.py"], result["adapterArguments"])
        self.assertNotIn("phpExecutable", result)

    def test_invalid_registration_does_not_change_config(self):
        before = self.config.read_bytes()
        with self.assertRaises(ValueError):
            setup.register(self.args("--adapter-executable", "python"))
        self.assertEqual(before, self.config.read_bytes())

    def publish(self, command, **kwargs):
        output = Path(command[command.index("-o") + 1])
        output.mkdir(parents=True)
        (output / "ServiceQueryEngine.dll").write_bytes(b"fixture")
        return subprocess.CompletedProcess(command, 0)

    def test_repeat_install_preserves_config_database_and_skill_backup(self):
        args = setup.parser().parse_args(["install", "--data-dir", str(self.data),
                                        "--codex-home", str(self.home)])
        before = self.config.read_bytes()
        database = self.data / "knowledge.db"
        database.write_bytes(b"existing knowledge")
        with patch.object(setup, "dotnet_path", return_value="dotnet"), \
             patch.object(setup.subprocess, "run", side_effect=self.publish):
            setup.install(args)
            first = setup.read_json(self.data / "installation.json")["server"]
            setup.install(args)
        self.assertEqual(before, self.config.read_bytes())
        self.assertEqual(b"existing knowledge", database.read_bytes())
        second = setup.read_json(self.data / "installation.json")["server"]
        self.assertNotEqual(first, second)
        self.assertTrue(Path(first).exists())
        self.assertEqual(1, len(list((self.data / "skill-backups").iterdir())))
        mcp = setup.read_json(self.data / "mcp.json")["mcpServers"]["service-query-engine"]
        self.assertEqual([second], mcp["args"])
        self.assertEqual(str(self.config.resolve()), mcp["env"]["SQE_CONFIG"])

    def test_publish_failure_does_not_install_skill_or_registration(self):
        args = setup.parser().parse_args(["install", "--data-dir", str(self.data),
                                        "--codex-home", str(self.home)])
        before = self.config.read_bytes()
        with patch.object(setup, "dotnet_path", return_value="dotnet"), \
             patch.object(setup.subprocess, "run",
                          side_effect=subprocess.CalledProcessError(1, "dotnet")):
            with self.assertRaises(subprocess.CalledProcessError):
                setup.install(args)
        self.assertEqual(before, self.config.read_bytes())
        self.assertFalse((self.data / "installation.json").exists())
        self.assertFalse(self.home.exists())


if __name__ == "__main__":
    unittest.main()
