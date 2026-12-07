using System.IO;
using System.Reflection;

namespace Bs1.AP.Client;

static class AppInfo
{
    public const string DisplayName = "BioShock Remastered Archipelago";
    public const string GitHubRepo = "LechapelierHD/BioShock-AP-site";
    public const string UpdateFeedUrl = "github:" + GitHubRepo;
    /* Doit rester = WORLD_VERSION / archipelago.json world_version. */
    public const string WorldVersion = YamlFile.FallbackWorldVersion;

    static string? _token;

    public static string UpdateToken
    {
        get
        {
            if (_token != null)
                return _token;
            _token = "";
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("update_token.txt");
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    _token = reader.ReadToEnd().Trim();
                }
            }
            catch (Exception)
            {
            }
            return _token;
        }
    }

    public static string Version
    {
        get
        {
            var version = typeof(AppInfo).Assembly.GetName().Version;
            return version == null ? "0.0.0" : version.Major + "." + version.Minor + "." + version.Build;
        }
    }

    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "bs1ap");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
