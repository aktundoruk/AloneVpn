using System.Collections;

namespace AloneVpn.OpenVpn;

internal static class HookEnvironment
{
    /// <summary>The environment OpenVPN passes to a hook (this process's own).</summary>
    public static Dictionary<string, string> Read()
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry is { Key: string key, Value: string value })
                env[key] = value;
        return env;
    }
}
