using System.Windows;
using System.Windows.Controls;
using DocScanTara.Core;
using DocScanTara.Scanning;
using ScanDevice = NAPS2.Scan.ScanDevice;

namespace DocScanTara.Views;

public partial class ScanView : UserControl, IPage
{
    static ScanService? _scanner;
    static readonly int[] Dpis = { 100, 150, 200, 300, 400, 600 };
    CancellationTokenSource? _cts;
    bool _ready, _loadingProfile;

    public ScanView()
    {
        InitializeComponent();
        foreach (var d in Dpis) DpiBox.Items.Add(d);
        Loaded += (_, _) => Init();
    }

    public void OnShown() => Init();

    void Init()
    {
        if (_ready || AppServices.Settings == null) return;
        _ready = true;
        CabinetBox.ItemsSource = AppServices.Cabinets;
        CabinetBox.SelectedIndex = 0;
        ReloadProfiles(AppServices.Settings.LastProfileIndex);
    }

    static ScanService Scanner => _scanner ??= new ScanService();

    // ------------------------------------------------------------------ ملفات الإعدادات
    void ReloadProfiles(int select)
    {
        var list = AppServices.Settings.Profiles;
        ProfilesBox.ItemsSource = null;
        ProfilesBox.ItemsSource = list;
        ProfilesBox.SelectedIndex = Math.Clamp(select, 0, list.Count - 1);
    }

    void Profiles_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilesBox.SelectedItem is not ScanProfile p) return;
        _loadingProfile = true;
        TwainRadio.IsChecked = p.Driver == ScanDriverKind.Twain;
        WiaRadio.IsChecked = p.Driver == ScanDriverKind.Wia;
        SourceBox.SelectedIndex = (int)p.Source;
        ColorBox.SelectedIndex = (int)p.Color;
        DpiBox.SelectedItem = Dpis.Contains(p.Dpi) ? p.Dpi : 200;
        DeskewBox.IsChecked = p.AutoDeskew;
        BlankBox.IsChecked = p.ExcludeBlankPages;
        NativeUiBox.IsChecked = p.ShowScannerUi;
        BrightnessSlider.Value = p.Brightness / 10.0;
        ContrastSlider.Value = p.Contrast / 10.0;
        SplitBox.SelectedIndex = (int)p.Split;
        PerDocBox.Text = p.PagesPerDocument.ToString();
        _loadingProfile = false;
        AppServices.Settings.LastProfileIndex = ProfilesBox.SelectedIndex;
        _ = RefreshDevicesAsync(p.DeviceId);
    }

    ScanProfile ReadProfile(string name)
    {
        var old = ProfilesBox.SelectedItem as ScanProfile;
        var dev = DeviceBox.SelectedItem as ScanDevice;
        return new ScanProfile
        {
            Name = name,
            Driver = WiaRadio.IsChecked == true ? ScanDriverKind.Wia : ScanDriverKind.Twain,
            DeviceId = dev?.ID ?? old?.DeviceId,
            DeviceName = dev?.Name ?? old?.DeviceName,
            Source = (ScanSource)Math.Max(0, SourceBox.SelectedIndex),
            Color = (ColorMode)Math.Max(0, ColorBox.SelectedIndex),
            Dpi = DpiBox.SelectedItem is int d ? d : 200,
            AutoDeskew = DeskewBox.IsChecked == true,
            ExcludeBlankPages = BlankBox.IsChecked == true,
            ShowScannerUi = NativeUiBox.IsChecked == true,
            Brightness = (int)(BrightnessSlider.Value * 10),
            Contrast = (int)(ContrastSlider.Value * 10),
            Split = (BatchSplit)Math.Max(0, SplitBox.SelectedIndex),
            PagesPerDocument = int.TryParse(PerDocBox.Text, out var n) && n > 0 ? n : 1,
        };
    }

    void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        int i = ProfilesBox.SelectedIndex;
        if (i < 0) return;
        var list = AppServices.Settings.Profiles;
        list[i] = ReadProfile(list[i].Name);
        AppServices.Settings.Save();
        ReloadProfiles(i);
        StatusText.Text = "تم حفظ الإعداد.";
    }

    void NewProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = InputBox.Ask("اسم الإعداد الجديد:", "إعداد جديد", "إعدادي");
        if (string.IsNullOrWhiteSpace(name)) return;
        var list = AppServices.Settings.Profiles;
        list.Add(ReadProfile(name.Trim()));
        AppServices.Settings.Save();
        ReloadProfiles(list.Count - 1);
    }

    void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        var list = AppServices.Settings.Profiles;
        if (list.Count <= 1 || ProfilesBox.SelectedIndex < 0) return;
        list.RemoveAt(ProfilesBox.SelectedIndex);
        AppServices.Settings.Save();
        ReloadProfiles(0);
    }

    // ------------------------------------------------------------------ السكنرات
    void Driver_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loadingProfile && _ready) _ = RefreshDevicesAsync(null);
    }

    void RefreshDevices_Click(object sender, RoutedEventArgs e) => _ = RefreshDevicesAsync(null);

    async Task RefreshDevicesAsync(string? selectId)
    {
        StatusText.Text = "جاري البحث عن السكنرات...";
        try
        {
            var driver = WiaRadio.IsChecked == true ? ScanDriverKind.Wia : ScanDriverKind.Twain;
            var devices = await Scanner.GetDevicesAsync(driver);
            DeviceBox.ItemsSource = devices;
            DeviceBox.SelectedItem = devices.FirstOrDefault(d => d.ID == selectId) ?? devices.FirstOrDefault();
            StatusText.Text = devices.Count == 0 ? "ما لكيت سكنر. تأكد إنه مشغّل ومربوط، أو جرّب نوع تعريف ثاني." : $"السكنرات: {devices.Count}";
        }
        catch (Exception ex)
        {
            AppServices.Log(ex);
            StatusText.Text = "تعذر البحث عن السكنرات: " + ex.Message;
        }
    }

    // ------------------------------------------------------------------ المسح
    void SingleOne_Click(object sender, RoutedEventArgs e) => QuickScan(batch: false, duplex: false);
    void SingleTwo_Click(object sender, RoutedEventArgs e) => QuickScan(batch: false, duplex: true);
    void BatchOne_Click(object sender, RoutedEventArgs e) => QuickScan(batch: true, duplex: false);
    void BatchTwo_Click(object sender, RoutedEventArgs e) => QuickScan(batch: true, duplex: true);

    /// <summary>
    /// مسح بضغطة: مفرد أو مجموعة، وجه واحد أو وجهين.
    /// الوجهين = تغذية وجهين. الوجه الواحد = التغذية (أو الزجاج إذا مختاره للمفرد).
    /// </summary>
    public async void QuickScan(bool batch, bool duplex)
    {
        Init();
        if (DeviceBox.SelectedItem == null)
            await RefreshDevicesAsync((ProfilesBox.SelectedItem as ScanProfile)?.DeviceId);
        if (duplex) SourceBox.SelectedIndex = (int)ScanSource.Duplex;
        else if (batch || SourceBox.SelectedIndex == (int)ScanSource.Duplex) SourceBox.SelectedIndex = (int)ScanSource.Feeder;
        await ScanAsync(batch);
    }
    void Cancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    async Task ScanAsync(bool batch)
    {
        if (CabinetBox.SelectedItem is not CabinetDefinition cab) return;
        if (DeviceBox.SelectedItem is not ScanDevice device)
        {
            MessageBox.Show("اختر السكنر أولاً.", "المسح الضوئي", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var profile = ReadProfile("current");
        SetBusy(true);
        _cts = new CancellationTokenSource();
        try
        {
            var temp = Path.Combine(AppServices.TempFolder, DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            var pages = await Scanner.ScanAsync(profile, device, temp,
                n => Dispatcher.BeginInvoke(new Action(() => StatusText.Text = $"جاري المسح... الصفحة {n}")), _cts.Token);

            if (pages.Count == 0)
            {
                StatusText.Text = "ما انمسحت أي صفحة.";
                return;
            }
            var groups = batch
                ? ScanService.Split(pages, profile.Split, profile.PagesPerDocument)
                : ScanService.Split(pages, BatchSplit.AllInOne, 1);

            StatusText.Text = $"انمسحت {pages.Count} صفحة. جاري الإضافة للسلة...";
            var (docs, errors) = await Workflow.SendToBasketAsync(cab, groups, moveSource: true);
            try { Directory.Delete(temp, true); } catch { }
            StatusText.Text = $"انمسحت {pages.Count} صفحة ← {docs.Count} كتاب في سلة {cab.Name}.";
            Workflow.AskAndOpenStore(cab, docs, errors);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "تم إيقاف المسح.";
        }
        catch (Exception ex)
        {
            AppServices.Log(ex);
            StatusText.Text = "خطأ بالمسح: " + ex.Message;
            MessageBox.Show("خطأ بالمسح:\n" + ex.Message, "المسح الضوئي", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    void SetBusy(bool busy)
    {
        SingleOneButton.IsEnabled = SingleTwoButton.IsEnabled = BatchOneButton.IsEnabled = BatchTwoButton.IsEnabled = !busy;
        CancelButton.IsEnabled = busy;
    }
}
