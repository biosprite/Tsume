using System.Windows.Media;

namespace Tsume.App.Theme;

/// <summary>
/// Icons, by name. Most come from "Segoe Fluent Icons", which ships with Windows 11;
/// brand icons that do not exist in that font are defined as frozen vector geometries below.
/// </summary>
public static class Glyphs
{
    public const string Brightness  = "";
    public const string Volume      = "";
    public const string Muted       = "";
    public const string Sustained   = "";   // lightning bolt
    public const string Boost       = "";   // flag

    public const string RefreshRate = "";   // speedometer
    public const string Resolution  = "\uE799";   // aspect ratio / display resolution
    public const string Fan         = "";   // snowflake
    public const string Keyboard    = "";
    public const string Screenshot  = "";   // camera
    public const string TaskManager = "";   // diagnostic
    public const string Desktop     = "";   // monitor

    public const string Lighting    = "";   // palette
    public const string Speed       = "";   // stopwatch
    public const string Sticks      = "";   // game controller
    public const string Buttons     = "";   // the A button
    public const string Steady      = "";   // pin
    public const string Link        = "";   // chain

    public const string Gamepad     = "";   // game controller (the same picture as Sticks)
    public const string Cursor      = "";   // mouse

    public const string Settings    ="";   // gear
    public const string Startup     = "";   // play
    public const string StartMenu   = "";   // all apps
    public const string Battery     = "";   // a full battery
    public const string Pause       ="";
    public const string Share       = "\uE72D";   // box with an arrow out
    public const string Quit        = "";   // cross

    public const string Upscaling   = "";   // arrows to the corners
    public const string Game        = "";
    public const string Download    = "";
    public const string Update      = "";   // circling arrow
    public const string Remove      = "";   // bin
    public const string Add         = "";   // plus
    public const string Sliders     = "";
    public const string GameMenu    = "";   // window with an arrow
    public const string Folder      = "";
    public const string Drive       = "";
    public const string Up          = "";
    public const string Chip        = "";
    public const string Plugin      = "\uEA86";   // puzzle piece (ASI plugin)
    public const string Counter     = "";   // heartbeat line
    public const string Overlay     = "\uE9D2";   // vertical metric bars (performance overlay)
    public const string Move        = "\uE7C2";   // four-way arrows (drag / position)
    public const string Touch       = "\uE815";   // touch pointer
    public const string Shield      = "\uEA18";   // shield (anti-cheat protection)
    public const string Warning     = "\uE7BA";   // warning triangle
    public const string Info        = "\uE946";   // circled info i
    public const string Proxy       = "";   // two arrows swapping
    public const string Chevron     = "";   // points right: this opens something
    public const string ChevronLeft = "\uE76B";   // points left
    public const string ChevronRight = "\uE76C";  // points right (matching pair for reorder controls)
    public const string ChevronDown = "\uE70D";   // points down: opens a dropdown
    public const string DockRight   = "\uE90D";   // panel pinned to the right edge
    public const string History     = "\uE81C";   // clock with reverse arrow (remember last page)
    public const string Tiles       = "\uF0E2";   // 2x2 tile grid
    public const string Minus       = "\uE738";   // minus sign (hide tile badge)
    public const string Hide        = "\uED1A";   // eye with slash (hide)

    public const string Customize   = "";   // paintbrush
    public const string Language    = "\uE774";   // globe
    public const string Edit        = "\uE70F";   // pencil
    public const string Tick        = "";
    public const string Developer   = "\uE943";   // code brackets </>
    public const string Inspect     = "\uE721";   // magnifying glass / hardware discovery
    public const string Record      = "\uE7C8";   // live watch circle

    public const string Power     = "";
    public const string Sleep       = "";   // moon
    public const string Restart     = "";
    public const string Lock        = "";
    public const string Back        = "";
    public const string Charging    = "";
    public const string Undo        = "\uE7A7";   // curved arrow left
    public const string Redo        = "\uE7A6";   // curved arrow right

    // Custom vector icons (rendered by Controls.GlyphIcon).
    public const string Steam       = "vector:steam";
    public const string Xbox        = "vector:xbox";
    public const string ButtonA     = "vector:button-a";
    public const string ButtonB     = "vector:button-b";

    private static readonly Lazy<Geometry> SteamGeometry = FrozenGeometry(
        "F1 M11.979 0C5.678 0 .511 4.86.022 11.037l6.432 2.658c.545-.371 1.203-.59 1.912-.59.063 0 .125.004.188.006l2.861-4.142V8.91c0-2.495 2.028-4.524 4.524-4.524 2.494 0 4.524 2.031 4.524 4.527s-2.03 4.525-4.524 4.525h-.105l-4.076 2.911c0 .052.004.105.004.159 0 1.875-1.515 3.396-3.39 3.396-1.635 0-3.016-1.173-3.331-2.727L.436 15.27C1.862 20.307 6.486 24 11.979 24c6.627 0 11.999-5.373 11.999-12S18.605 0 11.979 0z" +
        "M7.54 18.21l-1.473-.61c.262.543.714.999 1.314 1.25 1.297.539 2.793-.076 3.332-1.375.263-.63.264-1.319.005-1.949s-.75-1.121-1.377-1.383c-.624-.26-1.29-.249-1.878-.03l1.523.63c.956.4 1.409 1.5 1.009 2.455-.397.957-1.497 1.41-2.454 1.012H7.54z" +
        "M18.955 8.907c0-1.662-1.353-3.015-3.015-3.015-1.665 0-3.015 1.353-3.015 3.015 0 1.665 1.35 3.015 3.015 3.015 1.663 0 3.015-1.35 3.015-3.015z" +
        "M13.682 8.902c0-1.252 1.013-2.266 2.265-2.266 1.249 0 2.266 1.014 2.266 2.266 0 1.251-1.017 2.265-2.266 2.265-1.253 0-2.265-1.014-2.265-2.265z");

    private static readonly Lazy<Geometry> XboxGeometry = FrozenGeometry(
        "F1 M4.102 21.033C6.211 22.881 8.977 24 12 24c3.026 0 5.789-1.119 7.902-2.967 1.877-1.912-4.316-8.709-7.902-11.417-3.582 2.708-9.779 9.505-7.898 11.417z" +
        "M15.262 6.627c2.5 2.961 7.484 10.313 6.076 12.912C23.001 17.468 24 14.843 24 12c0-4.124-2.093-7.764-5.27-9.914-.004 0-3.468-.474-3.468 4.541z" +
        "M12 3.095C8.926 1.249 6.609.969 6.609.969 8.151.344 9.839 0 12 0c2.163 0 3.851.344 5.393.969 0 0-2.317.28-5.393 2.126z" +
        "M8.738 6.627C8.738 1.612 5.274 2.086 5.27 2.086 2.093 4.236 0 7.876 0 12c0 2.843.999 5.468 2.662 7.539-1.408-2.599 3.576-9.951 6.076-12.912z");

    private static readonly Lazy<Geometry> ButtonAGeometry = FrozenGeometry(
        "F0 M12,0 A12,12 0 1 1 12,24 A12,12 0 1 1 12,0 Z " +
        "M10.85,6.0 L13.15,6.0 L17.35,17.6 L15.0,17.6 L14.1,15.0 L9.9,15.0 L9.0,17.6 L6.65,17.6 Z " +
        "M12,8.9 L10.52,13.2 L13.48,13.2 Z");

    private static readonly Lazy<Geometry> ButtonBGeometry = FrozenGeometry(
        "F0 M12,0 A12,12 0 1 1 12,24 A12,12 0 1 1 12,0 Z " +
        "M7.6,6.2 L13.0,6.2 Q14.4,6.2 15.3,7.1 Q16.2,8.0 16.2,9.2 Q16.2,10.5 15.3,11.6 Q16.4,12.7 16.4,14.4 Q16.4,15.8 15.4,16.8 Q14.4,17.8 13.0,17.8 L7.6,17.8 Z " +
        "M9.8,8.2 L12.8,8.2 Q14.0,8.2 14.0,9.4 Q14.0,10.6 12.8,10.6 L9.8,10.6 Z " +
        "M9.8,12.8 L12.9,12.8 Q14.2,12.8 14.2,14.3 Q14.2,15.8 12.9,15.8 L9.8,15.8 Z");

    /// <summary>Returns the frozen vector geometry when <paramref name="glyph"/> names a custom vector icon.</summary>
    public static bool TryGetVector(string? glyph, out Geometry? geometry)
    {
        geometry = glyph switch
        {
            Steam   => SteamGeometry.Value,
            Xbox    => XboxGeometry.Value,
            ButtonA => ButtonAGeometry.Value,
            ButtonB => ButtonBGeometry.Value,
            _       => null,
        };
        return geometry is not null;
    }

    private static Lazy<Geometry> FrozenGeometry(string pathData) => new(() =>
    {
        var geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    });
}
