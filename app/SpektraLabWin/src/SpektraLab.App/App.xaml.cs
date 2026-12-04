using System.Windows;
using SpektraLab.App.ViewModels;
using SpektraLab.Core.Interop;
using SpektraLab.Core.Localization;
using SpektraLab.Core.Model;
using SpektraLab.Core.Session;
using SpektraLab.Core.Storage;

namespace SpektraLab.App;

public partial class App : Application
{
    private MainViewModel? _vm;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        bool smokeCheck = e.Args.Any(a => a.Equals("--smoke-check", StringComparison.OrdinalIgnoreCase));
        string? langArg = null;
        string? openFileArg = null;
        for (int i = 0; i < e.Args.Length; i++)
        {
            if (e.Args[i].Equals("--language", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
                langArg = e.Args[++i];
            else if (!e.Args[i].StartsWith("--", StringComparison.Ordinal) && System.IO.File.Exists(e.Args[i]))
                openFileArg = e.Args[i];
        }

        if (langArg != null)
            Localizer.Shared.Current = AppLanguageExtensions.FromCode(langArg);

        try
        {
            if (smokeCheck)
            {
                int exitCode = await RunSmokeCheckAsync();
                Shutdown(exitCode);
                return;
            }

            _vm = new MainViewModel();
            var win = new MainWindow(_vm);
            MainWindow = win;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            win.Show();

            if (openFileArg != null)
                await _vm.OpenFilePathAsync(openFileArg);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SpektraLab startup error: {ex}");
            if (!smokeCheck)
                MessageBox.Show(ex.Message, "SpektraLab Startup Error", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static async Task<int> RunSmokeCheckAsync()
    {
        string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"spk_smoke_{Guid.NewGuid():N}");
        var paths = new AppPaths(tempRoot);
        await using var vm = new MainViewModel(paths);

        // Verify full WPF window + XAML theme/icons + D3D11 HwndHost initialization offscreen/invisible
        var win = new MainWindow(vm)
        {
            Width = 1024,
            Height = 720,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            Left = -32000,
            Top = -32000
        };
        win.Show();

        // Develop a synthetic 149x100 frame through live Vulkan + Layer 2 + D3D11 viewport
        const int W = 149, H = 100;
        var rgb = new float[W * H * 3];
        for (int i = 0; i < W * H; i++)
        {
            rgb[i * 3 + 0] = 0.28f;
            rgb[i * 3 + 1] = 0.22f;
            rgb[i * 3 + 2] = 0.16f;
        }
        using var synth = EngineActor.CreateFloatFrame(W, H, 3, rgb);
        var edit = FrameEdit.CreateBorn("kodak_portra_400", "kodak_supra_endura", new PixelSize(W, H), false);
        await using var ses = await OpenFrameSession.OpenSyntheticAsync(vm.Engine, vm.Scheduler, vm.Settings, synth, edit, new PixelSize(W, H));

        if (ses.DevelopedFrame == null)
            throw new InvalidOperationException("Smoke check failed: no developed frame returned.");

        byte[] readback = ses.WithLayer2AndLocalLayers((l2, locals) =>
        {
            using var vp = NativeViewportBridge.Create(0, vm.Engine, 160, 120);
            vp.SetSource(ses.DevelopedFrame, null, locals, -1);
            vp.SetLayer2(l2);
            vp.SetViewState(ses.BuildViewState());
            return vp.ReadbackRgba8(160, 120);
        });

        int nonZero = 0;
        for (int i = 0; i < readback.Length; i += 4)
        {
            if (readback[i] > 0 || readback[i + 1] > 0 || readback[i + 2] > 0) nonZero++;
        }
        if (nonZero < 100)
            throw new InvalidOperationException($"Smoke check failed: insufficient rendered pixels ({nonZero}).");

        win.Close();
        try { if (System.IO.Directory.Exists(tempRoot)) System.IO.Directory.Delete(tempRoot, true); } catch { }
        Console.WriteLine($"SMOKE_OK {ses.DevelopedSize.Width}x{ses.DevelopedSize.Height} pixels={nonZero}");
        return 0;
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_vm != null) await _vm.DisposeAsync();
        base.OnExit(e);
    }
}
