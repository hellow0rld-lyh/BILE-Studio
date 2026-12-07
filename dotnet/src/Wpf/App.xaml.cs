// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;

namespace WC4.AnimationStudio.Editor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 3 && e.Args[0] == "--sprite-reliability-smoke")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                SpriteAuthoringWindow.RunReliabilitySmoke(e.Args[1], e.Args[2]);
                Shutdown(0);
            }
            catch (Exception exception)
            {
                if (!System.IO.File.Exists(e.Args[1]))
                    try { using var file = new System.IO.FileStream(e.Args[1], System.IO.FileMode.CreateNew);
                        System.Text.Json.JsonSerializer.Serialize(file, new { status = "FAIL", error = exception.ToString() }); }
                    catch (Exception) { }
                Shutdown(1);
            }
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--sprite-binding-review-smoke")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                SpriteAuthoringWindow.RunBindingReviewSmoke(e.Args[1]);
                Shutdown(0);
            }
            catch (Exception exception)
            {
                if (!System.IO.File.Exists(e.Args[1]))
                    try { using var file = new System.IO.FileStream(e.Args[1], System.IO.FileMode.CreateNew);
                        System.Text.Json.JsonSerializer.Serialize(file, new { Result = "Failed", Error = exception.ToString() }); }
                    catch (Exception) { }
                Shutdown(1);
            }
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--sprite-identity-smoke")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                SpriteAuthoringWindow.RunIdentitySmoke(e.Args[1]);
                Shutdown(0);
            }
            catch (Exception exception)
            {
                if (!System.IO.File.Exists(e.Args[1]))
                    try { using var file = new System.IO.FileStream(e.Args[1], System.IO.FileMode.CreateNew);
                        System.Text.Json.JsonSerializer.Serialize(file, new { Result = "Failed", Error = exception.ToString() }); }
                    catch (Exception) { }
                Shutdown(1);
            }
            return;
        }
        if (e.Args.Length == 6 && e.Args[0] == "--sprite-authoring-smoke")
        {
            try
            {
                SpriteAuthoringWindow.RunAuthoringSmoke(e.Args[1], e.Args[2], e.Args[3], e.Args[4], e.Args[5]);
                Shutdown(0);
            }
            catch (Exception exception)
            {
                if (!System.IO.File.Exists(e.Args[1]))
                    try { using var file = new System.IO.FileStream(e.Args[1], System.IO.FileMode.CreateNew);
                        System.Text.Json.JsonSerializer.Serialize(file, new { Result = "Failed", Error = exception.ToString() }); }
                    catch (Exception) { }
                Shutdown(1);
            }
            return;
        }
        if (e.Args.Length == 1 && e.Args[0] == "--sprite-authoring")
        {
            var authoring = new SpriteAuthoringWindow();
            MainWindow = authoring;
            authoring.Show();
            return;
        }
        if (e.Args.Contains("--smoke-test", StringComparer.Ordinal))
        {
            MainWindow smokeWindow = new();
            smokeWindow.Close();
            Shutdown(0);
            return;
        }

        MainWindow window = new();
        MainWindow = window;
        window.Show();
    }
}
