using System.Diagnostics;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using DocScanTara.Core;
using Microsoft.Win32;

namespace DocScanTara.Views;

public partial class SettingsView : UserControl, IPage
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    public void OnShown() => Refresh();

    void Refresh()
    {
        var s = AppServices.Settings;
        if (s == null) return;
        DataRootBox.Text = s.DataRoot;
        BackupBox.Text = s.BackupFolder;
        BuildCabinets();
        BuildDwRoots();
        AuditGrid.ItemsSource = AppServices.Store.Db.RecentAudit(300)
            .Select(a => new
            {
                a.At,
                a.User,
                a.Action,
                Cabinet = AppServices.Cabinets.FirstOrDefault(c => c.Id == a.Cabinet)?.Name ?? a.Cabinet,
                a.DocId,
                a.Details,
            }).ToList();
    }

    void BuildCabinets()
    {
        var panel = new StackPanel();
        foreach (var cab in AppServices.Cabinets)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var name = new TextBlock { Text = cab.Name, Width = 110, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(name, Dock.Left);
            row.Children.Add(name);

            var reset = new Button { Content = "الافتراضي", Tag = cab };
            reset.Click += (_, _) => SetBasket(cab, "");
            DockPanel.SetDock(reset, Dock.Right);
            var choose = new Button { Content = "اختيار سلة...", Tag = cab };
            choose.Click += (_, _) =>
            {
                var dlg = new OpenFolderDialog { Title = $"مجلد سلة {cab.Name}" };
                if (dlg.ShowDialog() == true) SetBasket(cab, dlg.FolderName);
            };
            DockPanel.SetDock(choose, Dock.Right);
            row.Children.Add(reset);
            row.Children.Add(choose);

            row.Children.Add(new TextBox
            {
                Text = AppServices.Settings.BasketPathFor(cab) + (string.IsNullOrEmpty(cab.BasketPath) ? "   (الافتراضي)" : ""),
                IsReadOnly = true,
                FlowDirection = FlowDirection.LeftToRight,
            });
            panel.Children.Add(row);
        }
        CabinetsList.Items.Clear();
        CabinetsList.Items.Add(panel);
    }

    // ------------------------------------------------------------------ أرشيف DocuWare
    void BuildDwRoots()
    {
        var panel = new StackPanel();
        var s = AppServices.Settings;
        foreach (var root in s.DocuWareRoots.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var remove = new Button { Content = "حذف", Style = (Style)FindResource("DangerButton") };
            remove.Click += (_, _) => { s.DocuWareRoots.Remove(root); s.Save(); BuildDwRoots(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);

            // وارد لو صادر؟
            var cabBox = new ComboBox { Width = 120, DisplayMemberPath = "Name", ToolTip = "هذا المجلد يعود لأي خزانة" };
            cabBox.ItemsSource = AppServices.Cabinets;
            var cabId = DocuWare.DwArchiveIndexer.CabinetFor(root);
            cabBox.SelectedItem = AppServices.Cabinets.FirstOrDefault(c => c.Id == cabId);
            cabBox.SelectionChanged += (_, _) =>
            {
                if (cabBox.SelectedItem is CabinetDefinition c && c.Id != DocuWare.DwArchiveIndexer.CabinetFor(root))
                {
                    s.FolderCabinets[root] = c.Id;
                    s.Save();
                    AppServices.Store.Db.ResetExternal(root);
                    DwStatus.Text = "تغيّر. اضغط \"تحديث الفهرس الآن\" حتى ينطبق.";
                }
            };
            DockPanel.SetDock(cabBox, Dock.Right);
            row.Children.Add(cabBox);

            row.Children.Add(new TextBox { Text = root, IsReadOnly = true, FlowDirection = FlowDirection.LeftToRight });
            panel.Children.Add(row);
        }
        if (s.DocuWareRoots.Count == 0)
            panel.Children.Add(new TextBlock { Text = "ما محدد أي مجلد. اضغط \"اكتشاف تلقائي\" أو \"إضافة مجلد\".", Style = (Style)FindResource("Hint") });
        DwRootsList.Items.Clear();
        DwRootsList.Items.Add(panel);
        DwStatus.Text = AppServices.DocuWareIndexing ? "جاري القراءة..." : $"بالفهرس: {AppServices.Store.Db.ExternalCount():N0} كتاب من DocuWare";
    }

    void DwAdd_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "مجلد حفظ خزانة DocuWare (مثل وارد.000001)" };
        if (dlg.ShowDialog() != true) return;
        var s = AppServices.Settings;
        if (!s.DocuWareRoots.Contains(dlg.FolderName, StringComparer.OrdinalIgnoreCase)) s.DocuWareRoots.Add(dlg.FolderName);
        s.Save();
        BuildDwRoots();
    }

    async void DwDetect_Click(object sender, RoutedEventArgs e)
    {
        DwStatus.Text = "جاري البحث بالبارتشنات...";
        var found = await Task.Run(() => DocuWare.DwArchiveIndexer.DetectRoots());
        var s = AppServices.Settings;
        int added = 0;
        foreach (var f in found)
            if (!s.DocuWareRoots.Contains(f, StringComparer.OrdinalIgnoreCase)) { s.DocuWareRoots.Add(f); added++; }
        s.DocuWareRootsDetected = true;
        s.Save();
        BuildDwRoots();
        DwStatus.Text = found.Count == 0 ? "ما لكيت مجلدات DocuWare. أضفها يدوياً." : $"لكيت {found.Count} مجلد (جديد: {added}).";
    }

    async void DwIndex_Click(object sender, RoutedEventArgs e)
    {
        var progress = new Progress<string>(m => DwStatus.Text = m);
        DwStatus.Text = "جاري القراءة...";
        AppServices.DocuWareIndexed += OnIndexed;
        await AppServices.IndexDocuWareAsync(progress);
    }

    void OnIndexed(string msg)
    {
        AppServices.DocuWareIndexed -= OnIndexed;
        Dispatcher.BeginInvoke(new Action(() => DwStatus.Text = msg));
    }

    void SetBasket(CabinetDefinition cab, string path)
    {
        if (path.Length > 0 && !File.Exists(Path.Combine(path, "BASKET.INI")))
        {
            var r = MessageBox.Show("هذا المجلد ما بيه BASKET.INI (مو سلة DocuWare).\nالبرنامج راح يسويه سلة جديدة. تستمر؟",
                "سلة", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }
        cab.BasketPath = path;
        AppServices.Settings.SaveCabinets(AppServices.Cabinets);
        AppServices.NotifyBasketsChanged();
        BuildCabinets();
    }

    void ChangeDataRoot_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "مكان حفظ بيانات البرنامج" };
        if (dlg.ShowDialog() != true) return;
        var s = AppServices.Settings;
        var newRoot = dlg.FolderName;
        // ننقل ملف الخزائن حتى ما تضيع الإعدادات
        Directory.CreateDirectory(newRoot);
        var newCab = Path.Combine(newRoot, "cabinets.json");
        if (!File.Exists(newCab) && File.Exists(s.CabinetsPath)) File.Copy(s.CabinetsPath, newCab);
        s.DataRoot = newRoot;
        s.Save();
        MessageBox.Show("تم. أعد تشغيل البرنامج حتى يشتغل على المكان الجديد.\n(البيانات القديمة ما انتقلت، تقدر تنقلها يدوياً إذا تريد)",
            "مكان البيانات", MessageBoxButton.OK, MessageBoxImage.Information);
        DataRootBox.Text = newRoot;
    }

    void OpenDataRoot_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", AppServices.Settings.DataRoot) { UseShellExecute = true });

    void EditCabinets_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show("راح ينفتح ملف الخزائن بالمفكرة. بعد التعديل احفظه واضغط \"إعادة تحميل الخزائن\".\n" +
                        "لا تغير قيمة key لحقل عنده بيانات محفوظة.",
            "الخزائن", MessageBoxButton.OK, MessageBoxImage.Information);
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{AppServices.Settings.CabinetsPath}\"") { UseShellExecute = true });
    }

    void ReloadCabinets_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AppServices.ReloadCabinets();
            MessageBox.Show("تم تحميل الخزائن. أعد تشغيل البرنامج حتى تتحدث كل الشاشات.", "الخزائن");
            BuildCabinets();
        }
        catch (Exception ex)
        {
            MessageBox.Show("بالملف خطأ:\n" + ex.Message, "الخزائن", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ------------------------------------------------------------------ النسخ الاحتياطي
    void ChooseBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "مجلد النسخ الاحتياطي" };
        if (dlg.ShowDialog() != true) return;
        AppServices.Settings.BackupFolder = dlg.FolderName;
        AppServices.Settings.Save();
        BackupBox.Text = dlg.FolderName;
    }

    async void Backup_Click(object sender, RoutedEventArgs e)
    {
        var s = AppServices.Settings;
        if (string.IsNullOrWhiteSpace(s.BackupFolder) || !Directory.Exists(s.BackupFolder))
        {
            ChooseBackup_Click(sender, e);
            if (string.IsNullOrWhiteSpace(s.BackupFolder)) return;
        }
        IsEnabled = false;
        BackupStatus.Text = "جاري النسخ...";
        try
        {
            var zip = await Task.Run(() => CreateBackup(s));
            AppServices.Store.Db.Audit("نسخ احتياطي", null, null, zip);
            BackupStatus.Text = "تم: " + zip;
        }
        catch (Exception ex)
        {
            AppServices.Log(ex);
            BackupStatus.Text = "فشل النسخ: " + ex.Message;
        }
        finally { IsEnabled = true; }
    }

    static string CreateBackup(AppSettings s)
    {
        var zipPath = Path.Combine(s.BackupFolder, $"DocScanTara_Backup_{DateTime.Now:yyyyMMdd_HHmm}.zip");
        var tmpDb = Path.Combine(Path.GetTempPath(), $"dst_{Guid.NewGuid():N}.db");
        AppServices.Store.Db.BackupTo(tmpDb);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(tmpDb, "archive.db");
            if (File.Exists(s.CabinetsPath)) zip.CreateEntryFromFile(s.CabinetsPath, "cabinets.json");
            if (Directory.Exists(s.ArchiveRoot))
                foreach (var f in Directory.EnumerateFiles(s.ArchiveRoot, "*", SearchOption.AllDirectories))
                    zip.CreateEntryFromFile(f, "Archive/" + Path.GetRelativePath(s.ArchiveRoot, f).Replace('\\', '/'), CompressionLevel.Fastest);
        }
        try { File.Delete(tmpDb); } catch { }
        return zipPath;
    }
}
