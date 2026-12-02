using System.Globalization;

namespace AloneVpn.Ipc;

/// <summary>How good the connection through the tunnel currently is, for a person rather than an engineer.</summary>
public enum ConnectionQuality
{
    /// <summary>Not measured yet.</summary>
    Unknown,
    Excellent,
    Good,
    Fair,
    Poor,
}

/// <summary>Turns measurements into the short Turkish texts the app shows.</summary>
public static class DisplayFormat
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>A transfer rate, in the bits-per-second units people know from their internet plan.</summary>
    public static string Speed(double bytesPerSecond)
    {
        var bits = Math.Max(0, bytesPerSecond) * 8;
        return bits switch
        {
            >= 1_000_000 => (bits / 1_000_000).ToString("0.0", Turkish) + " Mbps",
            >= 1_000 => (bits / 1_000).ToString("0", Turkish) + " kbps",
            _ => "0 kbps",
        };
    }

    /// <summary>An amount of data.</summary>
    public static string Data(long bytes)
    {
        double value = Math.Max(0, bytes);
        return value switch
        {
            >= 1024d * 1024 * 1024 => (value / (1024d * 1024 * 1024)).ToString("0.00", Turkish) + " GB",
            >= 1024d * 1024 => (value / (1024d * 1024)).ToString("0.0", Turkish) + " MB",
            >= 1024 => (value / 1024).ToString("0", Turkish) + " KB",
            _ => value.ToString("0", Turkish) + " B",
        };
    }

    /// <summary>A whole number with thousands separators, as written in Turkish.</summary>
    public static string Count(long value) => value.ToString("N0", Turkish);

    /// <summary>How long the connection has been up.</summary>
    public static string Duration(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        if (elapsed.TotalHours >= 24)
            return $"{(int)elapsed.TotalDays} gün {elapsed.Hours} sa";
        if (elapsed.TotalHours >= 1)
            return $"{(int)elapsed.TotalHours} sa {elapsed.Minutes} dk";
        if (elapsed.TotalMinutes >= 1)
            return $"{elapsed.Minutes} dk {elapsed.Seconds} sn";
        return $"{elapsed.Seconds} sn";
    }

    /// <summary>
    /// One word for the connection, from delay and loss. Loss weighs more: a
    /// fast line that drops packets is worse for a call than a slow steady one.
    /// </summary>
    public static ConnectionQuality Quality(double? latencyMs, double? lossPercent)
    {
        if (lossPercent >= 30)
            return ConnectionQuality.Poor;
        if (latencyMs is null)
            return lossPercent is null ? ConnectionQuality.Unknown : ConnectionQuality.Poor;
        if (lossPercent >= 10)
            return ConnectionQuality.Fair;

        return latencyMs switch
        {
            < 80 => ConnectionQuality.Excellent,
            < 150 => ConnectionQuality.Good,
            < 300 => ConnectionQuality.Fair,
            _ => ConnectionQuality.Poor,
        };
    }

    public static string QualityText(ConnectionQuality quality) => quality switch
    {
        ConnectionQuality.Excellent => "Çok iyi",
        ConnectionQuality.Good => "İyi",
        ConnectionQuality.Fair => "Orta",
        ConnectionQuality.Poor => "Zayıf",
        _ => "Ölçülüyor…",
    };

    /// <summary>A program's name as a person would say it: "Discord.exe" becomes "Discord".</summary>
    public static string AppName(string entry)
    {
        var name = entry.Trim();
        var slash = name.LastIndexOfAny(['/', '\\']);
        if (slash >= 0 && slash < name.Length - 1)
            name = name[(slash + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        // Invariant on purpose: Turkish casing would turn "itunes" into "İtunes".
        return name.Length == 0 ? entry : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
