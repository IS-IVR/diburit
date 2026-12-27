using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;
using Diburit.App.Services;
using Diburit.Audio.Windows;
using Diburit.Core.Audio;

namespace Diburit.App;

public partial class MainWindow : Window
{
    private readonly HfpBridgeClient _bridge = new();
    private readonly CallRecorderClient _recorder = new();
    private readonly ObservableCollection<PhoneDeviceItem> _devices = new();
    private readonly ObservableCollection<string> _contacts = new();
    private readonly ObservableCollection<string> _history = new();
    private readonly WindowsAudioEndpointCatalog _audioEndpointCatalog = new();
    private readonly ObservableCollection<AudioEndpointInfo> _renderAudioEndpoints = new();
    private readonly ObservableCollection<AudioEndpointInfo> _captureAudioEndpoints = new();
    private readonly WindowsAudioRouteProbe _audioRouteProbe = new();
    private bool _isMuted;

    public MainWindow()
    {
        InitializeComponent();
        DevicesComboBox.ItemsSource = _devices;
        ContactsList.ItemsSource = _contacts;
        HistoryList.ItemsSource = _history;
        ModemOutputComboBox.ItemsSource = _renderAudioEndpoints;
        CallAudioOutputComboBox.ItemsSource = _renderAudioEndpoints;
        ModemMicrophoneComboBox.ItemsSource = _captureAudioEndpoints;
        Loaded += (_, _) => RefreshAudioEndpoints();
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

    private void RefreshAudioEndpoints_Click(object sender, RoutedEventArgs e) =>
        RefreshAudioEndpoints();

    private void RefreshAudioEndpoints()
    {
        var previousModemId = (ModemOutputComboBox.SelectedItem as AudioEndpointInfo)?.Id;
        var previousMicrophoneId = (ModemMicrophoneComboBox.SelectedItem as AudioEndpointInfo)?.Id;
        var previousCallId = (CallAudioOutputComboBox.SelectedItem as AudioEndpointInfo)?.Id;

        try
        {
            var endpoints = _audioEndpointCatalog.EnumerateActiveEndpoints();
            _renderAudioEndpoints.Clear();
            _captureAudioEndpoints.Clear();

            foreach (var endpoint in endpoints.Where(item => item.Direction == AudioEndpointDirection.Render))
                _renderAudioEndpoints.Add(endpoint);
            foreach (var endpoint in endpoints.Where(item => item.Direction == AudioEndpointDirection.Capture))
                _captureAudioEndpoints.Add(endpoint);

            AudioEndpointInfo? captureDefault = null;
            AudioEndpointInfo? renderDefault = null;
            try { captureDefault = _audioEndpointCatalog.GetDefaultCommunicationsCaptureEndpoint(); }
            catch (Exception exception) { AddLog("לא נמצאה כניסת ברירת מחדל לתקשורת: " + exception.Message); }
            try { renderDefault = _audioEndpointCatalog.GetDefaultCommunicationsRenderEndpoint(); }
            catch (Exception exception) { AddLog("לא נמצאה יציאת ברירת מחדל לתקשורת: " + exception.Message); }

            ModemOutputComboBox.SelectedItem =
                _renderAudioEndpoints.FirstOrDefault(item => item.Id == previousModemId) ??
                _renderAudioEndpoints.FirstOrDefault(item => item.Id == renderDefault?.Id) ??
                _renderAudioEndpoints.FirstOrDefault();
            CallAudioOutputComboBox.SelectedItem =
                _renderAudioEndpoints.FirstOrDefault(item => item.Id == previousCallId) ??
                _renderAudioEndpoints.FirstOrDefault(item => item.Id == renderDefault?.Id);
            ModemMicrophoneComboBox.SelectedItem =
                _captureAudioEndpoints.FirstOrDefault(item => item.Id == previousMicrophoneId) ??
                _captureAudioEndpoints.FirstOrDefault(item => item.Id == captureDefault?.Id) ??
                _captureAudioEndpoints.FirstOrDefault();

            DefaultCommunicationsMicText.Text = captureDefault?.Name ?? "לא הוגדרה כניסת ברירת מחדל לתקשורת";
            DefaultCommunicationsRenderText.Text = renderDefault?.Name ?? "לא הוגדרה יציאת ברירת מחדל לתקשורת";
            AudioEndpointStatusText.Text = $"נמצאו {_renderAudioEndpoints.Count} התקני השמעה ו־{_captureAudioEndpoints.Count} התקני הקלטה פעילים.";
            AddLog("רשימת התקני השמע עודכנה.");
        }
        catch (Exception exception)
        {
            AudioEndpointStatusText.Text = "לא ניתן לקרוא את התקני השמע: " + exception.Message;
            DefaultCommunicationsMicText.Text = "לא זמין";
            DefaultCommunicationsRenderText.Text = "לא זמין";
            AddLog(AudioEndpointStatusText.Text);
        }
    }

    private async void TestAudioRoute_Click(object sender, RoutedEventArgs e)
    {
        if (ModemOutputComboBox.SelectedItem is not AudioEndpointInfo renderEndpoint ||
            ModemMicrophoneComboBox.SelectedItem is not AudioEndpointInfo captureEndpoint)
        {
            MessageBox.Show(
                "בחר יציאת השמעה ומיקרופון לפני בדיקת המסלול.",
                "בדיקת שמע",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var confirmation = MessageBox.Show(
            "הבדיקה תשמיע צליל קצר בעוצמה נמוכה ליציאת השמע שנבחרה ותבדוק אם הוא מגיע למיקרופון שנבחר. אין להריץ בזמן שיחה פעילה, אלא אם נבחרו התקנים וירטואליים ייעודיים. להמשיך?",
            "בדיקת מסלול שמע",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
            return;

        TestAudioRouteButton.IsEnabled = false;
        AudioEndpointStatusText.Text = "משמיע אות בדיקה ומודד את כניסת המיקרופון...";
        try
        {
            var result = await _audioRouteProbe.RunAsync(renderEndpoint.Id, captureEndpoint.Id);
            var analysis = result.Analysis;
            var rms = analysis.RmsLevel * 100;
            var tone = analysis.ToneAmplitude * 100;

            if (result.ToneDetected)
            {
                AudioEndpointStatusText.Text =
                    $"האות הגיע למיקרופון שנבחר. עוצמת 1kHz: {tone:F1}% | RMS: {rms:F1}% | דגימות: {analysis.SampleCount:N0}. זה מאמת את זוג ההתקנים בלבד, לא את ניתוב שיחת Bluetooth.";
                AddLog("בדיקת שמע הצליחה: האות הגיע מ־" + result.RenderEndpointName + " אל " + result.CaptureEndpointName + ".");
                MessageBox.Show(AudioEndpointStatusText.Text, "בדיקת שמע הצליחה", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                AudioEndpointStatusText.Text =
                    $"לא זוהה אות 1kHz במיקרופון. התקבלו {analysis.SampleCount:N0} דגימות; RMS: {rms:F1}%; עוצמת 1kHz: {tone:F1}%. בדוק שהיציאה מחוברת לכניסה הווירטואלית המתאימה ושההתקנים אינם מושתקים.";
                AddLog("בדיקת שמע לא זיהתה אות. יציאה: " + result.RenderEndpointName + "; כניסה: " + result.CaptureEndpointName + ".");
                MessageBox.Show(AudioEndpointStatusText.Text, "לא זוהה אות", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            AudioEndpointStatusText.Text = "בדיקת השמע בוטלה.";
        }
        catch (Exception exception)
        {
            AudioEndpointStatusText.Text = "בדיקת השמע נכשלה: " + exception.Message;
            AddLog(AudioEndpointStatusText.Text);
            MessageBox.Show(AudioEndpointStatusText.Text, "בדיקת שמע", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            TestAudioRouteButton.IsEnabled = true;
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

        await SendBridgeCommandAsync("dial", number);
    }

    private async void DialMore_Click(object sender, RoutedEventArgs e)
    {
        var number = NumberTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(number))
        {
            MessageBox.Show("יש להזין מספר טלפון לשיחה הנוספת.", "חיוג", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await SendBridgeCommandAsync("dialmore", number);
    }

    private async void Answer_Click(object sender, RoutedEventArgs e) =>
        await SendBridgeCommandAsync("answer");

    private async void End_Click(object sender, RoutedEventArgs e) =>
        await SendBridgeCommandAsync("end");

    private async void SecondCall_Click(object sender, RoutedEventArgs e) =>
        await SendBridgeCommandAsync("second");

    private async void RejectSecond_Click(object sender, RoutedEventArgs e) =>
        await SendBridgeCommandAsync("rejectsecond");

    private async void ToggleMute_Click(object sender, RoutedEventArgs e)
    {
        var command = _isMuted ? "unmute" : "mute";
        if (await SendBridgeCommandAsync(command))
        {
            _isMuted = !_isMuted;
            MuteButton.Content = _isMuted ? "בטל השתקה" : "השתק מיקרופון";
        }
    }

    private async void SendDtmf_Click(object sender, RoutedEventArgs e)
    {
        var key = DtmfTextBox.Text.Trim();
        if (key.Length != 1 || !("0123456789*#".Contains(key, StringComparison.Ordinal)))
        {
            MessageBox.Show("יש להזין ספרה אחת, * או #.", "שליחת שלוחה", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (await SendBridgeCommandAsync("dtmf", key))
            DtmfTextBox.Clear();
    }

    private async void RouteToPhone_Click(object sender, RoutedEventArgs e) =>
        await SendBridgeCommandAsync("tophone");

    private async void RouteToPc_Click(object sender, RoutedEventArgs e) =>
        await SendBridgeCommandAsync("topc");

    private async void Sound_Click(object sender, RoutedEventArgs e) =>
        await SendBridgeCommandAsync("sound");

    private async void LoadContacts_Click(object sender, RoutedEventArgs e)
    {
        var mac = GetSelectedPhoneMac();
        if (mac is null)
            return;

        _contacts.Clear();
        AddLog("קורא אנשי קשר מהטלפון...");
        await SendBridgeCommandAsync("phonebook", mac);
    }

    private async void LoadCalls_Click(object sender, RoutedEventArgs e)
    {
        var mac = GetSelectedPhoneMac();
        if (mac is null)
            return;

        _history.Clear();
        AddLog("קורא שיחות אחרונות מהטלפון...");
        await SendBridgeCommandAsync("calls", mac);
    }

    private string? GetSelectedPhoneMac()
    {
        if (DevicesComboBox.SelectedItem is not PhoneDeviceItem device)
        {
            MessageBox.Show("בחר טלפון מחובר או מצומד מהרשימה.", "דיבורית", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        var match = Regex.Match(device.Id, "([0-9A-Fa-f]{12})_C[0-9A-Fa-f]+");
        if (!match.Success)
        {
            AddLog("לא ניתן לחלץ כתובת Bluetooth ממזהה הטלפון.");
            return null;
        }

        var raw = match.Groups[1].Value.ToUpperInvariant();
        return string.Join(":", Enumerable.Range(0, 6).Select(index => raw.Substring(index * 2, 2)));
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

    private async Task<bool> SendBridgeCommandAsync(string command, string? argument = null)
    {
        try
        {
            await _bridge.SendAsync(command, argument);
            return true;
        }
        catch (Exception ex)
        {
            AddLog("לא ניתן לבצע " + command + ": " + ex.Message);
            return false;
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
            {
                PhoneStatusText.Text = "רכיב הדיבורית פועל.";
                PhoneStatusText.Foreground = System.Windows.Media.Brushes.DarkGreen;
                AddLog("רכיב HFP הופעל. Windows: " + Get(data, "os"));
                break;
            }

            case "device":
            {
                var id = Get(data, "id");
                var name = Get(data, "name");
                if (!string.IsNullOrWhiteSpace(id))
                    _devices.Add(new PhoneDeviceItem(id, string.IsNullOrWhiteSpace(name) ? id : name));
                break;
            }

            case "list_done":
            {
                PhoneStatusText.Text = "נמצאו " + Get(data, "count") + " התקני טלפון.";
                AddLog(PhoneStatusText.Text);
                break;
            }

            case "step":
                AddLog(Get(data, "name") + ": " + Get(data, "value"));
                break;

            case "attempt":
                AddLog("ניסיון התחברות " + Get(data, "n") + " מתוך " + Get(data, "of"));
                break;

            case "connected":
            {
                PhoneStatusText.Text = "הטלפון מחובר" +
                    (string.IsNullOrWhiteSpace(Get(data, "network")) ? "" : " לרשת " + Get(data, "network"));
                PhoneStatusText.Foreground = System.Windows.Media.Brushes.DarkGreen;
                AddLog(PhoneStatusText.Text);
                break;
            }

            case "connect_failed":
                PhoneStatusText.Text = "החיבור לטלפון נכשל: " + Get(data, "reason");
                PhoneStatusText.Foreground = System.Windows.Media.Brushes.Firebrick;
                AddLog(PhoneStatusText.Text);
                break;

            case "call":
            {
                var status = Get(data, "status");
                var number = Get(data, "number");
                var direction = Get(data, "direction");
                var audioDevice = Get(data, "audio");
                var routing = Get(data, "routing");
                var audioDescription = audioDevice switch
                {
                    "LocalDevice" => "השמע מנותב למחשב",
                    "RemoteDevice" => "השמע מנותב לטלפון",
                    "" => "",
                    _ => "התקן שמע: " + audioDevice
                };
                CallStatusText.Text = $"מצב שיחה: {status}" +
                    (string.IsNullOrWhiteSpace(number) ? "" : " | מספר: " + number) +
                    (string.IsNullOrWhiteSpace(direction) ? "" : " | " + direction) +
                    (string.IsNullOrWhiteSpace(audioDescription) ? "" : " | " + audioDescription) +
                    (string.IsNullOrWhiteSpace(routing) ? "" : " | מצב Bluetooth: " + routing);
                RecordingButton.IsEnabled = status == "Talking" || _recorder.IsRecording;
                AddLog(CallStatusText.Text);
                break;
            }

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

            case "phonebook":
            {
                var bytes = DecodeBase64(Get(data, "data"));
                foreach (var entry in ParseVCardRecords(bytes, isCallHistory: false))
                    _contacts.Add(entry);
                AddLog("נטענו " + _contacts.Count + " אנשי קשר.");
                break;
            }

            case "calls":
            {
                var bytes = DecodeBase64(Get(data, "data"));
                foreach (var entry in ParseVCardRecords(bytes, isCallHistory: true))
                    _history.Add(entry);
                AddLog("נטענו " + _history.Count + " רשומות שיחה.");
                break;
            }

            case "waiting":
                AddLog("שיחה נוספת: " + Get(data, "state") + " " + Get(data, "number"));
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

    private static byte[] DecodeBase64(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Array.Empty<byte>();

        try { return Convert.FromBase64String(value); }
        catch (FormatException) { return Array.Empty<byte>(); }
    }

    private static IReadOnlyList<string> ParseVCardRecords(byte[] raw, bool isCallHistory)
    {
        if (raw.Length == 0)
            return new[] { "לא נמצאו רשומות." };

        var text = Encoding.UTF8.GetString(raw).Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = new List<string>();

        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0)
                continue;

            var previousIsQuotedPrintable = lines.Count > 0 &&
                lines[^1].Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase) &&
                lines[^1].EndsWith("=", StringComparison.Ordinal);
            if (previousIsQuotedPrintable && line.IndexOf(':') < 0)
                lines[^1] = lines[^1][..^1] + line;
            else if ((line[0] is ' ' or '\t') && lines.Count > 0)
                lines[^1] += line[1..];
            else
                lines.Add(line);
        }

        var results = new List<string>();
        string? name = null;
        string? familyName = null;
        string? kind = null;
        string? callTime = null;
        var numbers = new List<string>();

        foreach (var line in lines)
        {
            var separator = line.IndexOf(':');
            if (separator < 0)
                continue;

            var header = line[..separator];
            var rawValue = line[(separator + 1)..].Trim();
            var parameters = header.Split(';', StringSplitOptions.RemoveEmptyEntries);
            var value = parameters.Any(parameter =>
                parameter.Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase))
                ? DecodeQuotedPrintable(rawValue)
                : rawValue;
            var field = parameters[0].Split('.').Last().ToUpperInvariant();

            if (field == "BEGIN")
            {
                name = null;
                familyName = null;
                kind = null;
                callTime = null;
                numbers.Clear();
                continue;
            }

            if (field == "FN")
            {
                name = UnescapeVCard(value);
            }
            else if (field == "N")
            {
                var pieces = Regex.Split(value, @"(?<!\\);").Select(UnescapeVCard).ToArray();
                var reordered = new[] {
                    pieces.Length > 1 ? pieces[1] : "",
                    pieces.Length > 2 ? pieces[2] : "",
                    pieces.Length > 0 ? pieces[0] : ""
                };
                familyName = string.Join(" ", reordered.Where(part => !string.IsNullOrWhiteSpace(part)));
            }
            else if (field == "TEL")
            {
                var number = Regex.Replace(UnescapeVCard(value), @"[^\d+*#]", "");
                if (!string.IsNullOrWhiteSpace(number))
                    numbers.Add(number);
            }
            else if (field == "X-IRMC-CALL-DATETIME")
            {
                callTime = value;
                kind = parameters.FirstOrDefault(parameter =>
                    parameter.Contains("MISSED", StringComparison.OrdinalIgnoreCase) ||
                    parameter.Contains("RECEIVED", StringComparison.OrdinalIgnoreCase) ||
                    parameter.Contains("DIALED", StringComparison.OrdinalIgnoreCase));
            }
            else if (field == "END")
            {
                var displayName = !string.IsNullOrWhiteSpace(name) ? name : familyName;
                if (string.IsNullOrWhiteSpace(displayName))
                    displayName = numbers.FirstOrDefault() ?? "איש קשר ללא שם";

                var numberText = numbers.Count == 0 ? "" : string.Join(", ", numbers.Distinct());
                if (isCallHistory)
                {
                    var kindText = TranslateCallKind(kind);
                    var dateText = string.IsNullOrWhiteSpace(callTime) ? "" : callTime;
                    results.Add(string.Join(" | ", new[] { kindText, dateText, displayName, numberText }
                        .Where(part => !string.IsNullOrWhiteSpace(part))));
                }
                else
                {
                    results.Add(string.IsNullOrWhiteSpace(numberText)
                        ? displayName
                        : displayName + " | " + numberText);
                }
            }
        }

        return results.Count == 0 ? new[] { "לא נמצאו רשומות בפורמט מוכר." } : results;
    }

    private static string TranslateCallKind(string? kind)
    {
        if (kind is null)
            return "שיחה";
        if (kind.Contains("MISSED", StringComparison.OrdinalIgnoreCase))
            return "שיחה שלא נענתה";
        if (kind.Contains("RECEIVED", StringComparison.OrdinalIgnoreCase))
            return "שיחה נכנסת";
        if (kind.Contains("DIALED", StringComparison.OrdinalIgnoreCase))
            return "שיחה יוצאת";
        return "שיחה";
    }

    private static string DecodeQuotedPrintable(string value)
    {
        using var bytes = new System.IO.MemoryStream();
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '=' && index + 2 < value.Length &&
                byte.TryParse(value.Substring(index + 1, 2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var decoded))
            {
                bytes.WriteByte(decoded);
                index += 2;
            }
            else
            {
                var encoded = Encoding.UTF8.GetBytes(value[index].ToString());
                bytes.Write(encoded, 0, encoded.Length);
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string UnescapeVCard(string value) =>
        value.Replace("\\n", " ").Replace("\\N", " ")
             .Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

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

    private static string Get(JsonElement data, string name)
    {
        if (!data.TryGetProperty(name, out var value))
            return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Null => "",
            _ => value.ToString()
        };
    }

    private void SetBusy(bool busy)
    {
        IsEnabled = !busy;
        Cursor = busy ? System.Windows.Input.Cursors.Wait : System.Windows.Input.Cursors.Arrow;
    }
}