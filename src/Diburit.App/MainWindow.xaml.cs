using System.Collections.ObjectModel;
using System.Windows;
using Microsoft.Win32;
using Diburit.App.Services;

namespace Diburit.App;

public partial class MainWindow : Window
{
    private readonly HfpBridgeClient _bridge = new();
    private readonly CallRecorderClient _recorder = new();
    private readonly ObservableCollection<PhoneDeviceItem> _devices = new();

    public MainWindow()
    {
        InitializeComponent();
        DevicesComboBox.ItemsSource = _devices;
        RecordingButton.IsEnabled = false;
        _bridge.MessageReceived += OnBridgeMessage;
        _bridge.Diagnostic += OnBridgeDiagnostic;
        _recorder.StatusChanged += OnRecorderStatus;
        Closed += async (_, _) =>
        {
            await _recorder.DisposeAsync();
            await _bridge.DisposeAsync();
        };
        AddLog("התוכנה הופעלה. להתקנה ראשונית יש ללחוץ על 'התקנת רכיב Bluetooth'.");
    }

    private async void InstallBridge_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try
        {
            var result = await BridgeInstaller.InstallAsync();
            PhoneStatusText.Text = "רכיב Bluetooth נרשם ב-Windows.";
            PhoneStatusText.Foreground = System.Windows.Media.Brushes.DarkGreen;
            AddLog(result);
            await RefreshDevicesAsync();
        }
        catch (Exception ex)
        {
            PhoneStatusText.Text = "התקנת רכיב Bluetooth נכשלה.";
            PhoneStatusText.Foreground = System.Windows.Media.Brushes.Firebrick;
            AddLog(ex.Message);
            MessageBox.Show(ex.Message, "התקנת רכיב Bluetooth", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e) =>
        await RefreshDevicesAsync();

    private async Task RefreshDevicesAsync()
    {
        _devices.Clear();
        try
        {
            PhoneStatusText.Text = "מחפש טלפונים מצומדים...";
            PhoneStatusText.Foreground = System.Windows.Media.Brushes.DarkSlateGray;
            await _bridge.SendAsync("list");
        }
        catch (Exception ex)
        {
            PhoneStatusText.Text = "לא ניתן להפעיל את רכיב הדיבורית.";
            AddLog(ex.Message);
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (DevicesComboBox.SelectedItem is not PhoneDeviceItem device)
        {
            MessageBox.Show("בחר טלפון מהרשימה.", "דיבורית", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            PhoneStatusText.Text = "מתחבר לטלפון...";
            await _bridge.SendAsync("connect", device.Id);
        }
        catch (Exception ex)
        {
            PhoneStatusText.Text = "החיבור נכשל.";
            AddLog(ex.Message);
        }
    }

    private async void Release_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _bridge.SendAsync("release");
            PhoneStatusText.Text = "החיבור לטלפון נותק.";
            CallStatusText.Text = "אין שיחה פעילה.";
        }
        catch (Exception ex) { AddLog(ex.Message); }
    }

    private async void Dial_Click(object sender, RoutedEventArgs e)
    {
        var number = NumberTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(number))
        {
            MessageBox.Show("יש להזין מספר טלפון.", "חיוג", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try { await _bridge.SendAsync("dial", number); }
        catch (Exception ex) { AddLog(ex.Message); }
    }

    private async void Answer_Click(object sender, RoutedEventArgs e)
    {
        try { await _bridge.SendAsync("answer"); }
        catch (Exception ex) { AddLog(ex.Message); }
    }

    private async void End_Click(object sender, RoutedEventArgs e)
    {
        try { await _bridge.SendAsync("end"); }
        catch (Exception ex) { AddLog(ex.Message); }
    }

    private async void ToggleRecording_Click(object sender, RoutedEventArgs e)
    {
        if (!_recorder.IsRecording)
        {
            var dialog = new SaveFileDialog
            {
                Title = "שמירת הקלטת שיחה",
                Filter = "קובץ שמע WAV (*.wav)|*.wav",
                DefaultExt = ".wav",
                AddExtension = true,
                FileName = "שיחה-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".wav"
            };

            if (dialog.ShowDialog(this) != true)
                return;

            try
            {
                RecordingButton.IsEnabled = false;
                await _recorder.StartAsync(dialog.FileName);
                RecordingButton.Content = "עצור הקלטה";
                AddLog("הקלטת השיחה החלה: " + dialog.FileName);
            }
            catch (Exception ex)
            {
                AddLog("לא ניתן להתחיל הקלטה: " + ex.Message);
                MessageBox.Show(ex.Message, "הקלטת שיחה", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                RecordingButton.IsEnabled = true;
            }
        }
        else
        {
            try
            {
                RecordingButton.IsEnabled = false;
                await _recorder.StopAsync();
                RecordingButton.Content = "התחל הקלטה";
                AddLog("ההקלטה נשמרה.");
            }
            catch (Exception ex)
            {
                AddLog("עצירת ההקלטה נכשלה: " + ex.Message);
                MessageBox.Show(ex.Message, "הקלטת שיחה", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                RecordingButton.Content = "התחל הקלטה";
                RecordingButton.IsEnabled = true;
            }
        }
    }

    private void OnBridgeMessage(HfpBridgeMessage message)
    {
        Dispatcher.BeginInvoke(new Action(() => HandleBridgeMessage(message)));
    }

    private void HandleBridgeMessage(HfpBridgeMessage message)
    {
        var data = message.Data;
        switch (message.EventName)
        {
            case "hello":
                PhoneStatusText.Text = "רכיב הדיבורית פועל.";
                PhoneStatusText.Foreground = System.Windows.Media.Brushes.DarkGreen;
                AddLog("רכיב HFP הופעל. Windows: " + Get(data, "os"));
                break;

            case "device":
                var id = Get(data, "id");
                var name = Get(data, "name");
                if (!string.IsNullOrWhiteSpace(id))
                    _devices.Add(new PhoneDeviceItem(id, string.IsNullOrWhiteSpace(name) ? id : name));
                break;

            case "list_done":
                PhoneStatusText.Text = "נמצאו " + Get(data, "count") + " התקני טלפון.";
                AddLog(PhoneStatusText.Text);
                break;

            case "step":
                AddLog(Get(data, "name") + ": " + Get(data, "value"));
                break;

            case "attempt":
                AddLog("ניסיון התחברות " + Get(data, "n") + " מתוך " + Get(data, "of"));
                break;

            case "connected":
                PhoneStatusText.Text = "הטלפון מחובר" +
                    (string.IsNullOrWhiteSpace(Get(data, "network")) ? "" : " לרשת " + Get(data, "network"));
                PhoneStatusText.Foreground = System.Windows.Media.Brushes.DarkGreen;
                AddLog(PhoneStatusText.Text);
                break;

            case "connect_failed":
                PhoneStatusText.Text = "החיבור לטלפון נכשל: " + Get(data, "reason");
                PhoneStatusText.Foreground = System.Windows.Media.Brushes.Firebrick;
                AddLog(PhoneStatusText.Text);
                break;

            case "call":
                var status = Get(data, "status");
                var number = Get(data, "number");
                var direction = Get(data, "direction");
                CallStatusText.Text = $"מצב שיחה: {status}" +
                    (string.IsNullOrWhiteSpace(number) ? "" : " | מספר: " + number) +
                    (string.IsNullOrWhiteSpace(direction) ? "" : " | " + direction);
                RecordingButton.IsEnabled = status == "Talking" || _recorder.IsRecording;
                AddLog(CallStatusText.Text);
                break;

            case "result":
                AddLog("תוצאת " + Get(data, "cmd") + ": " + Get(data, "status"));
                break;

            case "link":
                AddLog(Get(data, "state") == "lost" ? "הקשר לטלפון אבד." : "הקשר לטלפון חודש.");
                break;

            case "soundcheck":
                AddLog("בדיקת שמע: " + Get(data, "result") + "; ערוץ Hands-Free: " + Get(data, "phone_channel"));
                break;

            case "sound":
                AddLog("מדדי שמע: " + Get(data, "levels"));
                break;

            case "soundstuck":
                AddLog("Windows אישר ניתוב שמע, אך השמע עדיין אינו מגיע למחשב.");
                break;

            case "disconnected":
                PhoneStatusText.Text = "החיבור לטלפון נותק.";
                CallStatusText.Text = "אין שיחה פעילה.";
                AddLog(PhoneStatusText.Text);
                break;

            case "error":
                AddLog("שגיאת " + Get(data, "cmd") + ": " + Get(data, "message") + " " + Get(data, "code"));
                break;

            case "transfer_failed":
                AddLog("פעולת נתונים נכשלה: " + Get(data, "message"));
                break;

            default:
                AddLog("אירוע " + message.EventName);
                break;
        }
    }

    private void OnBridgeDiagnostic(string message)
    {
        Dispatcher.BeginInvoke(new Action(() => AddLog(message)));
    }

    private void OnRecorderStatus(string message)
    {
        Dispatcher.BeginInvoke(new Action(() => AddLog("הקלטה: " + message)));
    }

    private void AddLog(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        LogsList.Items.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + message);
        while (LogsList.Items.Count > 150)
            LogsList.Items.RemoveAt(0);
        if (LogsList.Items.Count > 0)
            LogsList.ScrollIntoView(LogsList.Items[LogsList.Items.Count - 1]);
    }

    private static string Get(System.Text.Json.JsonElement data, string name)
    {
        if (!data.TryGetProperty(name, out var value))
            return "";
        return value.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String => value.GetString() ?? "",
            System.Text.Json.JsonValueKind.Null => "",
            _ => value.ToString()
        };
    }

    private void SetBusy(bool busy)
    {
        IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : System.Windows.Input.Cursors.Arrow;
    }
}