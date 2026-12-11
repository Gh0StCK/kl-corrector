namespace LanguageSwitcher.Input;

internal static class InputConstants
{
    // ASCII "LSWI". События с этой меткой созданы Language Switcher.
    public static readonly nuint SyntheticInputMarker = 0x4C535749;
    // ASCII "LSRO". A physical key replayed after an overlapping space.
    public static readonly nuint SpaceRolloverReplayMarker = 0x4C53524F;
}
