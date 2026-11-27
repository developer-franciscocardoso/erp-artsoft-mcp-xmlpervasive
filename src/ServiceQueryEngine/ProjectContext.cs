namespace ServiceQueryEngine;

public sealed record ProjectSettings
{
    public string Root { get; init; } = "";
    public string PhpExecutable { get; init; } = "php";
    public string Environment { get; init; } = "production";
    public string? DefaultCompanyConfigKey { get; init; }
    public string? AdapterExecutable { get; init; }
    public string[] AdapterArguments { get; init; } = [];
    public string[] AdapterSourceFiles { get; init; } = [];

    public void Validate(bool checkFiles = true)
    {
        Guard.Environment(Environment);
        Guard.Require(Path.IsPathFullyQualified(Root)
            && (!checkFiles || Directory.Exists(Root)), "invalid_project",
            "Project root must be an existing absolute directory.");
        if (AdapterExecutable == null)
        {
            Guard.Require(!checkFiles || File.Exists(Path.Combine(Root,
                "bootstrap", "app.php")), "invalid_project",
                "The built-in adapter requires a Laravel project.");
            Guard.Require(AdapterArguments.Length == 0
                && AdapterSourceFiles.Length == 0, "invalid_adapter",
                "Custom adapter options require adapterExecutable.");
            return;
        }
        Guard.Require(!string.IsNullOrWhiteSpace(AdapterExecutable)
            && AdapterSourceFiles.Length > 0, "invalid_adapter",
            "A custom adapter requires an executable and source files.");
        foreach (var file in AdapterSourceFiles)
        {
            Guard.Require(!string.IsNullOrWhiteSpace(file)
                && (!checkFiles || File.Exists(Path.GetFullPath(file, Root))),
                "invalid_adapter", "Adapter source file not found.");
        }
    }
}

public sealed record ConnectionInfo(string Code, string Name, int Year,
    bool Enabled, string Revision);

public sealed record ConnectionInventory(ConnectionInfo[] Connections,
    string? DefaultCompany);

public sealed record ProjectContext(string Project, string Company,
    int Year, string Environment, string Revision)
{
    public string Key => Redaction.Hash(Json.Serialize(new
    {
        Project, Company, Year, Environment, Revision
    }));
}

public sealed record ContextResolution(string Status,
    ProjectContext? Context, ConnectionInfo[] Candidates, string Reason);

public static class ContextResolver
{
    public static ContextResolution Resolve(string project,
        string environment, ConnectionInventory inventory,
        string? company, int? year, int currentYear)
    {
        Guard.Environment(environment);
        Guard.Require(year is null or >= 1900 and <= 9999,
            "invalid_year", "Ano inválido.");
        var requestedYear = year ?? currentYear;
        var selected = company ?? inventory.DefaultCompany;
        var candidates = inventory.Connections.Where(c => c.Enabled
            && c.Year == requestedYear).ToArray();
        var matches = selected == null ? candidates
            : candidates.Where(c => string.Equals(c.Code, selected,
                StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1)
        {
            return new("selection_required", null,
                inventory.Connections, selected == null
                    ? "Indique empresa e ano entre as ligações disponíveis."
                    : "Empresa indicada/predefinida não é elegível ou única.");
        }
        var match = matches[0];
        return new("resolved", new(project, match.Code, match.Year,
            environment, match.Revision), candidates,
            company != null ? "explicit" : selected != null
                ? "configured_default" : "unique_current_year");
    }
}
