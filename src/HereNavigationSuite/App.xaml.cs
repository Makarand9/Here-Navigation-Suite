using System;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using HereNavigationSuite.Core;

namespace HereNavigationSuite
{
    sealed partial class App : Application
    {
        public App()
        {
            this.InitializeComponent();
            this.Suspending += OnSuspending;
            this.UnhandledException += OnUnhandledException;
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                DiagLog.Error("GLOBAL", "Unhandled exception intercepted: " + (e.Exception != null ? e.Exception.Message : e.Message));
                e.Handled = true;
            }
            catch
            {
                e.Handled = true;
            }
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            try
            {
                // Hide system StatusBar cleanly in BOTH Portrait & Landscape (authentic WP8.1 HERE Maps/Drive+ full-screen)
                ApplicationView.PreferredLaunchWindowingMode = ApplicationViewWindowingMode.FullScreen;
                ApplicationView.GetForCurrentView().TryEnterFullScreenMode();
            }
            catch { }

            MemoryAndBatteryGuard.Initialize();
            if (!LiveTileService.IsNavigatingActive)
            {
                LiveTileService.ClearToLogo();
            }
            DiagLog.Info("APP", "HERE Navigation Suite v" + UpdateService.CurrentVersion + " launched.");

            Frame rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                Window.Current.Content = rootFrame;
            }

            if (rootFrame.Content == null)
            {
                rootFrame.Navigate(typeof(MainPage), e.Arguments);
            }
            Window.Current.Activate();
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                if (!LiveTileService.IsNavigatingActive)
                {
                    DiagLog.Info("APP", "Suspending idle — keeping Modern 1 logo on Start Tile.");
                    LiveTileService.ClearToLogo();
                }
                else
                {
                    DiagLog.Info("APP", "Suspending during active navigation — keeping Live Tile active.");
                }
            }
            catch { }
            finally
            {
                deferral.Complete();
            }
        }
    }
}
