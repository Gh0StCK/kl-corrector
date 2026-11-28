namespace LanguageSwitcher.Input;

public sealed record UnverifiedInputContext(
    ForegroundApplicationIdentity Application,
    string Evidence,
    bool IsExplicitCommand = false);
