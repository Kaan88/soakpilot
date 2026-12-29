using System.IO;
using System.Reflection;

// Build flavour, read from assembly metadata. occt-cli is built with Patch=false: it never
// patches or modifies OCCT. The metadata only names the product and its log file.
internal static class Brand
{
    public static readonly string Name = Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? "occt-cli";
    public static readonly string LogFile = Name + ".log";

    // true = runtime-maintenance detail stays out of the log and console
    public static readonly bool Quiet = Metadata("Quiet") == "true";

    // true = this build never modifies OCCT in any way (always true for occt-cli)
    public static readonly bool NoPatch = Metadata("Patch") == "false";

    static string? Metadata(string key)
    {
        try
        {
            return Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;
        }
        catch { return null; }
    }
}
