using AprsStation.Core.Validation;

namespace AprsStation.Core.Storage;

/// <summary>Disposicion de carpetas del usuario. Separa lo PERSISTENTE (config\, secrets\, data\) de lo REGENERABLE (generated\, logs\).
/// Nunca depende de la carpeta de instalacion.</summary>
public sealed class AppPaths
{
    public const string HomeEnvVar = "APRSSTATION_HOME";

    public string Root { get; }
    public string ProfilesDir => Path.Combine(Root, "config", "profiles");
    public string SecretsDir => Path.Combine(Root, "secrets");
    public string DataDir => Path.Combine(Root, "data");
    public string LogsDir => Path.Combine(Root, "logs");
    public string GeneratedRoot => Path.Combine(Root, "generated");

    public AppPaths(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("Raiz vacia.", nameof(root));
        Root = Path.GetFullPath(root).TrimEnd('\\', '/');
        AprsStation.Core.Safety.Isolation.RequireNotProduction(Root);
        // Aislamiento: la carpeta de estado del iGate de produccion es %LOCALAPPDATA%\AprsStation. Esta aplicacion jamas la usa.
        var prod = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AprsStation");
        if (string.Equals(Root, prod, StringComparison.OrdinalIgnoreCase) || Root.StartsWith(prod + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La carpeta de datos coincide con la del iGate de produccion: " + Root);
    }

    /// <summary>APRSSTATION_HOME si existe; si no, %LOCALAPPDATA%\AprsStation1 (distinta de la de produccion).</summary>
    public static AppPaths Default()
    {
        var env = Environment.GetEnvironmentVariable(HomeEnvVar);
        if (!string.IsNullOrWhiteSpace(env)) return new AppPaths(env);
        return new AppPaths(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AprsStation1"));
    }

    public string ProfilePath(string id)
    {
        if (!ProfileValidator.IsValidId(id)) throw new ArgumentException("Id de perfil invalido.", nameof(id));
        return Path.Combine(ProfilesDir, id + ".json");
    }

    public string GeneratedDir(string id)
    {
        if (!ProfileValidator.IsValidId(id)) throw new ArgumentException("Id de perfil invalido.", nameof(id));
        return Path.Combine(GeneratedRoot, id);
    }
}
