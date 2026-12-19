using Serilog;
using System;
using SS14.Launcher.Utility;

namespace SS14.Launcher;

public static class ConfigConstants
{
    public static readonly bool DoVersionCheck = true;

    // Refresh login tokens if they're within <this much> of expiry.
    public static readonly TimeSpan TokenRefreshThreshold = TimeSpan.FromDays(15);

    // If the user leaves the launcher running for absolute ages, this is how often we'll update their login tokens.
    public static readonly TimeSpan TokenRefreshInterval = TimeSpan.FromDays(7);

    // The amount of time before a server is considered timed out for status checks.
    public static readonly TimeSpan ServerStatusTimeout = TimeSpan.FromSeconds(5);

    // Check the command queue this often.
    public static readonly TimeSpan CommandQueueCheckInterval = TimeSpan.FromSeconds(1);

    public const string LauncherCommandsNamedPipeName = "SS14.Launcher.CommandPipe";
    // Amount of time to wait before the launcher decides to ignore named pipes entirely to keep the rest of the launcher functional.
    public const int LauncherCommandsNamedPipeTimeout = 150;
    // How long a new launcher waits for the primary launcher to answer its version announcement.
    public const int LauncherCommandsVersionReplyTimeout = 500;
    // How long a new launcher waits for an older primary launcher to close after it agreed to make way.
    public const int LauncherCommandsTakeOverTimeout = 10000;
    // Amount of time to wait to let a redialling client properly die
    public const int LauncherCommandsRedialWaitTimeout = 1000;

    public static readonly UrlFallbackSetStats InfraRoute = new(2);
    public static readonly UrlFallbackSetStats CdnRoute = new(2);

    public static readonly UrlFallbackSet AuthUrl = new(["https://auth.spacestation14.com/", "https://auth.fallback.spacestation14.com/"], InfraRoute);
    public static readonly UrlFallbackSet[] DefaultHubUrls = [new(["https://hub.spacestation14.com/", "https://hub.fallback.spacestation14.com/"], InfraRoute)];
    public const string DiscordUrl = "https://discord.ss14.io/";
    // We never talk to the account site ourselves, it just follows wherever auth and hub ended up.
    // If we only get through via the fallback, the browser probably won't do any better on the primary.
    private static readonly UrlFallbackSet AccountBaseUrl = new([
        "https://account.spacestation14.com/Identity/Account/",
        "https://account.fallback.spacestation14.com/Identity/Account/"
    ], InfraRoute);
    public static readonly UrlFallbackSet AccountManagementUrl = AccountBaseUrl + "Manage";
    public static readonly UrlFallbackSet AccountRegisterUrl = AccountBaseUrl + "Register";
    public static readonly UrlFallbackSet AccountResendConfirmationUrl = AccountBaseUrl + "ResendEmailConfirmation";
    public static readonly UrlFallbackSet AccountForgotPasswordUrl = AccountBaseUrl + "ForgotPassword";
    public const string WebsiteUrl = "https://spacestation14.com";
    public const string DownloadUrl = "https://spacestation14.com/about/nightlies/";
    public const string NewsFeedUrl = "https://spacestation14.com/post/index.xml";
    public const string TranslateUrl = "https://docs.spacestation14.com/en/general-development/contributing-translations.html";
    public static bool IsAuthOverride;

    private static readonly UrlFallbackSet RobustBuildsBaseUrl = new([
        "https://robust-builds.cdn.spacestation14.com/",
        "https://robust-builds.fallback.cdn.spacestation14.com/"
    ], CdnRoute);

    private static readonly UrlFallbackSet LauncherDataBaseUrl = new([
        "https://launcher-data.cdn.spacestation14.com/",
        "https://launcher-data.fallback.cdn.spacestation14.com/"
    ], CdnRoute);

    public static readonly UrlFallbackSet RobustBuildsManifest = RobustBuildsBaseUrl + "manifest.json";
    public static readonly UrlFallbackSet RobustModulesManifest = RobustBuildsBaseUrl + "modules.json";

    // How long to keep cached copies of Robust manifests.
    // TODO: Take this from Cache-Control header responses instead.
    public static readonly TimeSpan RobustManifestCacheTime = TimeSpan.FromMinutes(15);

    public static readonly UrlFallbackSet UrlLauncherInfo = LauncherDataBaseUrl + "info.json";
    public static readonly UrlFallbackSet UrlAssetsBase = LauncherDataBaseUrl + "assets/";

    public const string FallbackUsername = "JoeGenero";

    static ConfigConstants()
    {
        var envVarAuthUrl = Environment.GetEnvironmentVariable("SS14_LAUNCHER_OVERRIDE_AUTH_URL");
        if (!string.IsNullOrEmpty(envVarAuthUrl))
        {
            Log.Information("Auth override envar detected. Switching to: {AuthUrl}", envVarAuthUrl);
            AuthUrl = new UrlFallbackSet([envVarAuthUrl]);
#if !DEBUG
            IsAuthOverride = true;
#endif
        }
    }
}
