using System.Windows;
using Diburit.Audio.Windows;
using Diburit.Bluetooth.Windows;

namespace Diburit.App;

public partial class MainWindow : Window
{
    private readonly WindowsAudioEndpointCatalog _audioCatalog = new();
    private readonly WindowsHfpHandsFreeProbe _hfpProbe = new();

    public MainWindow()
    {
        InitializeComponent();

        var status = _hfpProbe.GetStatus();
        HfpStatusText.Text = status.Status;
        HfpDetailText.Text = status.RequiredNextStep;

        RefreshAudioDevices();
    }

    private void RefreshAudio_Click(object sender, RoutedEventArgs e) =>
        RefreshAudioDevices();

    private void RefreshAudioDevices()
    {
        try
        {
            var devices = _audioCatalog.EnumerateActiveEndpoints();
            AudioDevicesList.ItemsSource = devices
                .Select(device => $"{(device.Direction == Diburit.Core.Audio.AudioEndpointDirection.Capture ? "קלט" : "פלט")} | {device.Name} | {device.State}")
                .ToArray();

            if (devices.Count == 0)
                AudioDevicesList.ItemsSource = new[] { "לא נמצאו התקני שמע פעילים." };
        }
        catch (Exception exception)
        {
            AudioDevicesList.ItemsSource = new[]
            {
                $"לא ניתן לסרוק את התקני השמע: {exception.Message}"
            };
        }
    }
}