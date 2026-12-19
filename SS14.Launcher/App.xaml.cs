using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using JetBrains.Annotations;
using Serilog;
using Splat;
using SS14.Launcher.Errors;
using SS14.Launcher.Localization;
using SS14.Launcher.Models;
using SS14.Launcher.Models.ContentManagement;
using SS14.Launcher.Models.Data;
using SS14.Launcher.Models.OverrideAssets;
using SS14.Launcher.Utility;
using SS14.Launcher.ViewModels;
using SS14.Launcher.Views;

namespace SS14.Launcher;

public class App : Application
{
    private static readonly Dictionary<string, AssetDef> AssetDefs = new()
    {
        ["WindowIcon"] = new AssetDef("icon.ico", AssetType.WindowIcon),
        ["LogoLong"] = new AssetDef("logo-long.png", AssetType.Bitmap),
    };

    private readonly OverrideAssetsManager _overrideAssets;

    private readonly Dictionary<string, object> _baseAssets = new();

    // XAML insists on a parameterless constructor existing, despite this never being used.
    [UsedImplicitly]
    public App()
    {
        throw new InvalidOperationException();
    }

    public App(OverrideAssetsManager overrideAssets)
    {
        _overrideAssets = overrideAssets;
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        LoadBaseAssets();
        IconsLoader.Load(this);

        _overrideAssets.AssetsChanged += OnAssetsChanged;
    }

    private void LoadBaseAssets()
    {
        foreach (var (name, (path, type)) in AssetDefs)
        {
            using var dataStream = AssetLoader.Open(new Uri($"avares://SS14.Launcher/Assets/{path}"));

            var asset = LoadAsset(type, dataStream);

            _baseAssets.Add(name, asset);
            Resources.Add(name, asset);
        }
    }

    private void OnAssetsChanged(OverrideAssetsChanged obj)
    {
        foreach (var (name, data) in obj.Files)
        {
            if (!AssetDefs.TryGetValue(name, out var def))
            {
                Log.Warning("Unable to find asset def for asset: '{AssetName}'", name);
                continue;
            }

            var ms = new MemoryStream(data, writable: false);
            var asset = LoadAsset(def.Type, ms);

            Resources[name] = asset;
        }

        // Clear assets not given to base data.
        foreach (var (name, asset) in _baseAssets)
        {
            if (!obj.Files.ContainsKey(name))
                Resources[name] = asset;
        }
    }

    private static object LoadAsset(AssetType type, Stream data)
    {
        return type switch
        {
            AssetType.Bitmap => new Bitmap(data),
            AssetType.WindowIcon => new WindowIcon(data),
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    private sealed record AssetDef(string DefaultPath, AssetType Type);

    private enum AssetType
    {
        Bitmap,
        WindowIcon
    }

    // Called when Avalonia init is done
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Startup += OnStartup;
            desktop.Exit += OnExit;
        }
    }

    // This many unhandled UI exceptions within this long means something is broken for good.
    private const int UnhandledErrorLimit = 5;
    private static readonly TimeSpan UnhandledErrorWindow = TimeSpan.FromSeconds(10);

    private void OnStartup(object? s, ControlledApplicationLifetimeStartupEventArgs e)
    {
        Program.UiStarting = false;

        var loc = Locator.Current.GetRequiredService<LocalizationManager>();
        var msgr = Locator.Current.GetRequiredService<LauncherMessaging>();
        var contentManager = Locator.Current.GetRequiredService<ContentManager>();
        var overrideAssets = Locator.Current.GetRequiredService<OverrideAssetsManager>();
        var launcherInfo = Locator.Current.GetRequiredService<LauncherInfoManager>();

        loc.Initialize();
        launcherInfo.Initialize();
        contentManager.Initialize();
        overrideAssets.Initialize();

        var viewModel = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = viewModel
        };

        // Exceptions from UI handlers (async void methods and so on) would otherwise take the whole launcher down.
        // But if they keep coming, carrying on only fills the log and leaves a broken window, so give up instead.
        var errorLimiter = new ErrorRateLimiter(UnhandledErrorLimit, UnhandledErrorWindow);
        var givingUp = false; // The "Shits cooked" flag
        Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            args.Handled = true;

            // Already on the way out, the rest of the errors don't matter any more.
            if (givingUp)
                return;

            var code = ErrorClassifier.ClassifyPrecisely(args.Exception) ?? ErrorCodes.GenBackground;
            Log.Error(args.Exception, "Unhandled exception on the UI thread ({ErrorCode})", code);

            if (errorLimiter.Record(DateTimeOffset.UtcNow))
            {
                givingUp = true;

                Log.Fatal("{Limit} unhandled UI exceptions within {Window}, closing the launcher ({ErrorCode})",
                    UnhandledErrorLimit, UnhandledErrorWindow, code);
                SaveSettingsBeforeExit();
                Log.CloseAndFlush();

                var dialog = new Thread(() => FatalErrorDialog.Show(code,
                    "Space Station 14 Launcher ran into too many errors and has to close."));
                dialog.Start();
                dialog.Join();

                Environment.Exit(1);
                return;
            }

            viewModel.ShowErrorOverlay("error-overlay-title-unexpected", "error-overlay-desc-unexpected", code);
        };

        viewModel.OnWindowInitialized();

        // Environment.Exit skips the cleanup Main would do.
        // Attempts to save, but at this point the launcher is already beyond saving, so it may fail.
        // With any luck, only the ui is fucked and we can still cleanly close the db...
        static void SaveSettingsBeforeExit()
        {
            try
            {
                var cfg = Locator.Current.GetRequiredService<DataManager>();
                if (!Task.Run(cfg.Close).Wait(TimeSpan.FromSeconds(3)))
                    Log.Warning("Saving settings before exit took too long, giving up");
            }
            catch (Exception e)
            {
                Log.Warning(e, "Could not save settings before exit");
            }
        }

        loc.LanguageSwitched += () =>
        {
            window.ReloadContent();

            // Reloading content isn't a smooth process anyway, so let's do some housekeeping while we're at it.
            GC.Collect();
        };

        new FavoritesPrefetcher().Start();

        var lc = new LauncherCommands(viewModel);
        lc.RunCommandTask();
        Locator.CurrentMutable.RegisterConstant(lc);
        msgr.StartServerTask(lc);

        if (ConfigConstants.IsAuthOverride)
        {
            Log.Information("Auth URL override detected: {AuthUrl}.", ConfigConstants.AuthUrl.Urls);
            viewModel.ShouldShowAuthOverrideWarning = true;
        }

        if (OperatingSystem.IsMacOS() && LauncherDiagnostics.GetProcessorModel().Contains("VirtualApple"))
        {
            Log.Information("Apple Silicon in Rosetta (VirtualApple) mode detected.");
            viewModel.ShouldShowRosettaWarning = true;
        }

        window.Show();
    }

    private void OnExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        var msgr = Locator.Current.GetRequiredService<LauncherMessaging>();
        msgr.StopAndWait();
    }
}
