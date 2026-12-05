using System;
using Windows.ApplicationModel.Activation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
namespace BlueBerry
{
    sealed partial class App : Application
    {
        public App() { InitializeComponent(); UnhandledException += (s, e) => { e.Handled = true; }; }
        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            if (Plat.I == null)
            {
                Plat.I = new UwpPlatform();
                Account.I.Load(); Library.I.Load(); SyncEngine.I.Load();
            }
            var frame = Window.Current.Content as Frame;
            if (frame == null) { frame = new Frame(); Window.Current.Content = frame; }
            if (frame.Content == null) frame.Navigate(typeof(MainPage));
            Window.Current.Activate();
        }
    }
}
