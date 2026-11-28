namespace LanguageSwitcher.Diagnostics;

internal static class BetaDiagnostics
{
    internal static bool Enabled =>
#if BETA_DIAGNOSTICS
        true;
#else
        false;
#endif
}
