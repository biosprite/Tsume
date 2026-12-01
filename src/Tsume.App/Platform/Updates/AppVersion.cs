using System.Reflection;

namespace Tsume.App.Platform.Updates;

/// <summary>
/// Comparable Tsume version parsed from release tags (<c>v1.3</c>, <c>v1.3.1</c>) and assembly versions
/// (<c>1.3.1</c>, or <c>1.3.1.57</c> for a local/CI test build).
/// Omitted trailing components normalize to zero so <c>1.3</c> equals <c>1.3.0</c>, while a test build
/// (<c>1.3.1.57</c>) compares newer than its base release (<c>1.3.1</c>) and older than the next release (<c>1.3.2</c>).
/// </summary>
public readonly record struct AppVersion(int Major, int Minor, int Patch, int Build) : IComparable<AppVersion>
{
    public static AppVersion Current { get; } = ReadAssemblyVersion();

    public string DisplayText => Build > 0
        ? $"{Major}.{Minor}.{Patch}.{Build}"
        : Patch > 0
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}";

    public string DisplayTag => "v" + DisplayText;

    public bool IsNewerThan(AppVersion other) => CompareTo(other) > 0;

    public int CompareTo(AppVersion other)
    {
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;

        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;

        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;

        return Build.CompareTo(other.Build);
    }

    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Parses a stable numeric version string with 2 to 4 dot-separated parts (optional leading <c>v</c>
    /// and optional <c>+metadata</c> suffix). Prerelease labels such as <c>-beta.1</c> are rejected.
    /// </summary>
    public static bool TryParse(string? text, out AppVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var span = text.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
            span = span[1..];

        var plus = span.IndexOf('+');
        if (plus >= 0) span = span[..plus];

        if (span.IsEmpty || span.Contains('-')) return false;

        var parts = span.ToString().Split('.');
        if (parts.Length is < 2 or > 4) return false;

        Span<int> nums = stackalloc int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
                return false;
            nums[i] = value;
        }

        version = new AppVersion(nums[0], nums[1], nums[2], nums[3]);
        return true;
    }

    private static AppVersion ReadAssemblyVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParse(info, out var parsed)) return parsed;

        var v = asm.GetName().Version;
        return v is null
            ? new AppVersion(0, 0, 0, 0)
            : new AppVersion(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));
    }

    public override string ToString() => DisplayTag;
}
