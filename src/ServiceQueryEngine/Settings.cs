namespace ServiceQueryEngine;

public sealed record EndpointSettings
{
    public string BaseUrl { get; init; } = "";
    public bool Enabled { get; init; }
    public string Adapter { get; init; } = "none";
    public string? UsernameVariable { get; init; }
    public string? PasswordVariable { get; init; }
    public string? BearerVariable { get; init; }
    public string Database { get; init; } = "";
    public string WorkDate { get; init; } = "";
}

public sealed record Settings
{
    public bool MutationsEnabled { get; init; }
    public int TimeoutSeconds { get; init; } = 15;
    public int ResultLimit { get; init; } = 100;
    public int InventoryTtlMinutes { get; init; } = 1440;
    public int SchemaTtlMinutes { get; init; } = 15;
    public string TimeZone { get; init; } = "Europe/Lisbon";
    public Dictionary<string, ProjectSettings> Projects { get; init; } = [];
    public ReadSettings Reads { get; init; } = new();
    public Dictionary<string,
        EndpointSettings> Environments { get; init; } = [];

    public static Settings Load()
    {
        var path = Environment.GetEnvironmentVariable("SQE_CONFIG");
        var settings = string.IsNullOrEmpty(path) ? new Settings()
            : Json.Read<Settings>(File.ReadAllText(path));
        Guard.Require(settings.TimeoutSeconds is >= 1 and <= 60,
            "invalid_config", "Timeout inválido.");
        Guard.Require(settings.ResultLimit is >= 1 and <= 1000,
            "invalid_config", "Limite inválido.");
        Guard.Require(settings.InventoryTtlMinutes is >= 1 and <= 10080
            && settings.SchemaTtlMinutes is >= 1 and <= 1440,
            "invalid_config", "Validade de metadados inválida.");
        _ = TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone);
        Guard.Require(settings.Reads.CollectionMinutes is >= 1 and <= 1440,
            "invalid_read_config", "Prazo de recolha inválido.");
        foreach (var name in settings.Reads.Connections.Keys)
        {
            Guard.Require(name.Length is > 0 and <= 128,
                "invalid_read_config", "Nome de ligação inválido.");
        }
        foreach (var project in settings.Projects.Values)
        {
            project.Validate(checkFiles: false);
        }
        return settings;
    }

    public EndpointSettings Endpoint(string name, string adapter)
    {
        Guard.Environment(name);
        Guard.Require(Environments.TryGetValue(name, out var endpoint)
            && endpoint.Enabled && endpoint.Adapter == adapter,
            "environment_disabled", "Ambiente ou adaptador desativado.");
        Guard.Require(Uri.TryCreate(endpoint!.BaseUrl, UriKind.Absolute,
            out var uri) && (uri.Scheme == "https" ||
            name == "test" && uri.Scheme == "http" && uri.IsLoopback)
            && uri.UserInfo == "" && uri.Query == "" && uri.Fragment == "",
            "invalid_endpoint", "Endpoint inválido; HTTPS obrigatório.");
        return endpoint;
    }

    public static string StorePath => Environment.GetEnvironmentVariable(
        "SQE_DATABASE") ?? Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),
            "ServiceQueryEngine", "knowledge.db");
}
