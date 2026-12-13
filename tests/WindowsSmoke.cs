using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

static class WindowsSmoke
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindow(string className, string title);

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    static T Find<T>(Control root, string text = null) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T && (text == null || child.Text == text)) return (T)child;
            var nested = Find<T>(child, text);
            if (nested != null) return nested;
        }
        return null;
    }

    static async Task Until(Func<bool> condition, string label)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed.TotalSeconds > 50) throw new Exception("Timed out: " + label);
            await Task.Delay(25);
        }
        Console.WriteLine(label + " OK (" + watch.ElapsedMilliseconds + "ms)");
    }

    static object Invoke(Form app, string name, params object[] args)
    {
        return app.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(app, args);
    }

    static IEnumerable<Control> Children(Control control)
    {
        return control.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Children(c)));
    }

    static int Count(EngineClient worker, string path) { return (int)worker.Run(new { op = "count", path = path })["count"]; }

    static async Task Run(MainWindow app, string data)
    {
        var explorer = app.Controls.Find("ExplorerMenu", true).OfType<Button>().Single();
        var shortcutFolder = Path.Combine(data, "SendTo");
        Invoke(app, "RefreshExplorerMenu", shortcutFolder);
        if (explorer.Text != "탐색기 메뉴 · 미등록") throw new Exception("Missing unregistered state");
        ExplorerMergeMenu.Register(shortcutFolder, Application.ExecutablePath);
        Invoke(app, "RefreshExplorerMenu", shortcutFolder);
        if (explorer.Text != "탐색기 메뉴 · 등록됨") throw new Exception("Missing registered state");
        string shortcutPath = ExplorerMergeMenu.ShortcutPath(shortcutFolder);
        if (!File.Exists(shortcutPath)) throw new Exception("Explorer registration did not create the shortcut");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        try
        {
            if (shortcut.TargetPath != Application.ExecutablePath || shortcut.Arguments != "--merge")
                throw new Exception("Explorer shortcut does not launch the app in merge mode");
        }
        finally
        {
            Marshal.ReleaseComObject(shortcut);
            Marshal.ReleaseComObject(shell);
        }
        ExplorerMergeMenu.Unregister(shortcutFolder);
        if (File.Exists(shortcutPath)) throw new Exception("Explorer menu registration was not removed");
        Invoke(app, "RefreshExplorerMenu", shortcutFolder);
        if (explorer.Text != "탐색기 메뉴 · 미등록") throw new Exception("Registration state did not reset");
        Console.WriteLine("Explorer menu registered and unregistered states OK");
        var inputFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "samples");
        var inputs = new[] { "05-three-pages.pdf", "03-landscape.jpg", "01-spreadsheet.xlsx" };
        using (var launched = new MainWindow(new[] { "--merge" }.Concat(inputs.Select(name => Path.Combine(inputFolder, name))).ToArray()))
        {
            launched.Show(app);
            var grid = Find<MergeFileGrid>(launched);
            await Until(() => grid.Rows.Count == inputs.Length, "Explorer launch queues all selected files");
            var names = grid.Rows.Cast<DataGridViewRow>().Select(row => (string)row.Cells[MergeFileGrid.FileNameColumn].Value);
            if (!names.SequenceEqual(inputs) || Find<TabControl>(launched).TabPages.Count != 1 || Find<MergeView>(launched).IsWorking)
                throw new Exception("Explorer launch did not queue all mixed files in order for confirmation");
            launched.Close();
        }
        Console.WriteLine("Explorer launch stages mixed files without starting the merge OK");
        VerifyButtonPaint();
        var tabs = Find<TabControl>(app);
        VerifyTabWheel(app, tabs);
        var merge = Find<MergeView>(app);
        var recentHeading = Find<Label>(merge, "최근 병합");
        if (recentHeading == null || recentHeading.Visible)
            throw new Exception("Recent results must stay hidden before the first successful merge");
        if (app.Text != "JinPDF" || Find<Label>(app, "JinPDF") == null) throw new Exception("New name must appear in the window and header");
        if (tabs.TabPages.Count != 1 || tabs.TabPages[0].Text != "파일 병합") throw new Exception("Pinned merge tab missing");
        var samples = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "samples");
        var initial = Directory.CreateDirectory(Path.Combine(data, "처음 추가한 곳")).FullName;
        var later = Directory.CreateDirectory(Path.Combine(data, "나머지 파일")).FullName;
        var files = Directory.GetFiles(samples).OrderBy(f => f).ToArray();
        var copies = files.Select((f, index) => Path.Combine(index == 0 ? initial : later, Path.GetFileName(f))).ToArray();
        for (int i = 0; i < files.Length; i++) File.Copy(files[i], copies[i]);
        var excludedFolder = Directory.CreateDirectory(Path.Combine(data, "목록에서 뺄 파일")).FullName;
        var excluded = new[] { "exclude-first.pdf", "exclude-second.pdf", "exclude-third.pdf" }
            .Select(name => Path.Combine(excludedFolder, name)).ToArray();
        foreach (var path in excluded) File.Copy(copies[4], path);
        merge.AddFiles(excluded.Take(1));
        merge.AddFiles(copies);
        merge.AddFiles(excluded.Skip(1));
        var save = Find<Button>(merge, "병합하기");
        var rows = Find<DataGridView>(merge);
        var exclude = Find<Button>(merge, "선택 항목 제외");
        if (save.Top <= 0 || save.PointToScreen(Point.Empty).Y <= rows.PointToScreen(Point.Empty).Y + rows.Height)
            throw new Exception("Merge button must be below the file list");
        var scrollbar = Children(rows).OfType<VScrollBar>().FirstOrDefault(control => control.Visible);
        if (scrollbar != null)
        {
            var point = scrollbar.PointToScreen(new Point(scrollbar.Width / 2, scrollbar.Height / 2));
            DropGridRow(rows, 0, point, DragDropEffects.None);
            if ((string)rows.Rows[0].Cells["File"].Value != Path.GetFileName(excluded[0]))
                throw new Exception("Dropping over the scrollbar changed the file order");
        }
        ClickGridCell(rows, "Exclude", 0);
        if (rows.Rows.Count != 7 || (string)rows.Rows[0].Cells["File"].Value != Path.GetFileName(copies[0]))
            throw new Exception("Removing from the row excluded the wrong file");
        if (exclude.Enabled) throw new Exception("Exclude action requires checked rows");
        rows.Rows[5].Cells["Check"].Value = true;
        rows.Rows[6].Cells["Check"].Value = true;
        if (!exclude.Enabled) throw new Exception("Checking rows did not enable the exclusion action");
        exclude.PerformClick();
        if (rows.Rows.Count != 5 || !excluded.All(File.Exists))
            throw new Exception("Multi-selection failed or removed original files from disk");
        Console.WriteLine("Per-row removal, multi-selection removal and untouched originals OK");
        await Task.Delay(750);
        if (!save.Enabled || rows.Rows.Count != 5 || merge.IsWorking || rows.Rows.Cast<DataGridViewRow>().Any(row => (string)row.Cells["State"].Value != "병합 대기") ||
            Directory.GetDirectories(data, "JinPDF-*").Any(folder => Directory.GetFiles(folder, "*.pdf").Length > 0))
            throw new Exception("Adding files started conversion before the merge button was clicked");
        Console.WriteLine("Adding mixed files stages them without conversion OK");
        Find<Button>(merge, "전체선택").PerformClick();
        if (((MergeFileGrid)rows).CheckedRows().Length != 5 || Find<Label>(merge, "5 / 5개 선택") == null)
            throw new Exception("Merge select all failed");
        Capture(app, Path.Combine(data, "merge-select-all.png"));
        Find<Button>(merge, "선택 해제").PerformClick();
        if (((MergeFileGrid)rows).CheckedRows().Length != 0 || exclude.Enabled)
            throw new Exception("Merge clear selection failed");
        Console.WriteLine("Merge select all and clear OK");
        rows.Rows[1].Cells["Check"].Value = true;
        Capture(app, Path.Combine(data, "merge-preview.png"));
        DragGridRow(rows, 0, 1);
        if ((string)rows.Rows[0].Cells["File"].Value != Path.GetFileName(copies[1]))
            throw new Exception("Dropping a row did not reorder the file list");
        rows.CurrentCell = rows.Rows[1].Cells["File"];
        typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(rows,
            new object[] { new KeyEventArgs(Keys.Alt | Keys.Up) });
        if ((string)rows.Rows[0].Cells["File"].Value != Path.GetFileName(copies[0]))
            throw new Exception("Moving a row up did not reorder the file list");
        rows.CurrentCell = rows.Rows[0].Cells["File"];
        typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(rows,
            new object[] { new KeyEventArgs(Keys.Alt | Keys.Down) });
        if ((string)rows.Rows[0].Cells["File"].Value != Path.GetFileName(copies[1]) || !Equals(rows.Rows[0].Cells["Check"].Value, true))
            throw new Exception("Reorder failed or lost an exclusion checkbox");
        save.PerformClick();
        if (!Find<ProgressBar>(merge).Visible) throw new Exception("Missing merge progress");
        string combined = Path.Combine(initial, "01-spreadsheet_병합.pdf");
        await Until(() => tabs.TabPages.Count == 2, "Merge after reordering opens a new tab");
        if (!File.Exists(combined) || Directory.GetFiles(later, "*_병합.pdf").Length != 0) throw new Exception("Wrong merge location");
        if (rows.Rows.Count != 0 || save.Enabled) throw new Exception("Successful merge left files in the queue");

        var mergedView = (DocumentView)tabs.SelectedTab.Tag;
        var mergedCanvas = Children(mergedView).OfType<PictureBox>().Single(box => box.Dock == DockStyle.Fill);
        await Until(() => mergedCanvas.Image != null, "Merged document page renders");
        var previousImage = mergedCanvas.Image;
        VerifyMergeDetails(mergedView, new[] { "02-presentation.pptx 2쪽 1–2쪽", "01-spreadsheet.xlsx 1쪽 3쪽",
            "03-landscape.jpg 1쪽 4쪽", "04-portrait.png 1쪽 5쪽", "05-three-pages.pdf 3쪽 6–8쪽" }, 2);
        await Until(() => mergedCanvas.Image != previousImage, "Jumped-to document page renders");
        Capture(app, Path.Combine(data, "merged-tab-file-details.png"));
        Find<Button>(mergedView, "파일별 장수 ▾").PerformClick();
        if (Find<ListView>(mergedView).Visible) throw new Exception("Result details did not collapse");
        mergedView.Navigate(0);
        var marginOption = Find<CheckBox>(app, "인쇄 여백");
        var marginInput = Children(app).OfType<NumericUpDown>().Single(input => input.AccessibleName == "인쇄 여백 (mm)");
        if (!marginOption.Visible || marginOption.Checked || marginInput.Enabled || marginInput.Value != 15)
            throw new Exception("Incorrect print margin controls or defaults");
        marginOption.Checked = true;
        if (!marginInput.Enabled) throw new Exception("Custom print margin cannot be edited");
        marginInput.Value = 10;
        marginOption.Checked = false;
        if (marginInput.Enabled || marginInput.Value != 10) throw new Exception("Disabling print margins lost the entered size");
        if (!PressViewerKey(tabs, Keys.Right) || mergedView.Page != 1 ||
            !PressViewerKey(tabs, Keys.Down) || mergedView.Page != 2 ||
            !PressViewerKey(tabs, Keys.Left) || mergedView.Page != 1 ||
            !PressViewerKey(tabs, Keys.Up) || mergedView.Page != 0 ||
            !PressViewerKey(tabs, Keys.Left) || mergedView.Page != 0)
            throw new Exception("Arrow keys did not navigate the merged PDF or respect the first page");
        tabs.SelectedIndex = 0;
        if (!recentHeading.Visible || Find<ListView>(merge) != null ||
            Find<Label>(merge, "01-spreadsheet_병합.pdf · 파일 5개 · 총 8쪽") == null)
            throw new Exception("The merge workspace should show the latest summary without the per-file list");
        var normalSize = app.Size;
        app.Size = app.MinimumSize;
        await Task.Yield();
        if (rows.ClientSize.Height <= rows.ColumnHeadersHeight || !merge.ClientRectangle.Contains(merge.PointToClient(save.PointToScreen(Point.Empty))))
            throw new Exception(string.Format("The expanded result hides the file list or merge action in a small window. Merge view {0}, file grid {1}, header {2}, button at {3}",
                merge.ClientSize, rows.ClientSize, rows.ColumnHeadersHeight, merge.PointToClient(save.PointToScreen(Point.Empty))));
        app.Size = normalSize;
        tabs.SelectedIndex = 1;
        await Until(() => mergedCanvas.Image != null && Children(mergedView).OfType<PictureBox>().Count(p => p.Image != null) >= 3,
            "Viewer and thumbnails render");
        VerifyViewerZoom(app, tabs, mergedView);
        await VerifySharpZoom(tabs, mergedView);
        await VerifyViewerRotation(tabs, mergedView);
        Find<Button>(mergedView, "전체선택").PerformClick();
        foreach (string caption in new[] { "전체선택", "선택 해제", "↶ 왼쪽 회전", "↷ 오른쪽 회전" })
        {
            var button = Find<Button>(mergedView, caption);
            if (!button.Parent.ClientRectangle.Contains(button.Bounds)) throw new Exception("Clipped document button: " + caption);
        }
        Capture(app, Path.Combine(data, "document-select-all.png"));
        Find<Button>(mergedView, "선택 해제").PerformClick();
        var checks = Children(mergedView).OfType<CheckBox>().Take(2).ToArray();
        foreach (var box in checks) box.Checked = true;
        // Accept the actual confirmation modal using the test UI thread.
        using (var accept = new System.Windows.Forms.Timer { Interval = 250 })
        {
            accept.Tick += delegate {
                IntPtr window = FindWindow("#32770", "선택 페이지 삭제");
                uint owner;
                if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out owner) == 0 || owner != Process.GetCurrentProcess().Id) return;
                PostMessage(window, 0x0111, new IntPtr(1), IntPtr.Zero);
                accept.Stop();
            };
            accept.Start();
            Find<Button>(mergedView, "선택 페이지 삭제").PerformClick();
        }
        string edited = Path.Combine(initial, "01-spreadsheet_병합_편집됨.pdf");
        await Until(() => tabs.TabPages.Count == 3, "Selected page deletion opens edited PDF");
        using (var worker = new EngineClient())
        {
            if (Count(worker, combined) != 8 || Count(worker, edited) != 6) throw new Exception("Wrong source/edited page count");
            var editedView = (DocumentView)tabs.SelectedTab.Tag;
            if (Find<ListView>(editedView) != null) throw new Exception("Edited result has out-of-date merge ranges");
            Invoke(app, "ShowComparison", mergedView, editedView);
            if (Find<SplitContainer>(tabs.SelectedTab) == null) throw new Exception("Comparison split missing");
            await Until(() => Children(tabs.SelectedTab).OfType<PictureBox>().Count(p => p.Image != null) == 2, "Side by side PDF render");
            foreach (var pane in Children(tabs.SelectedTab).OfType<DocumentView>())
            {
                var button = Find<Button>(pane, "↷ 오른쪽 회전");
                if (!button.Parent.ClientRectangle.Contains(button.Bounds)) throw new Exception("Clipped comparison rotate button " + button.Bounds + " in " + button.Parent.ClientRectangle);
            }
            Capture(app, Path.Combine(data, "comparison-preview.png"));
            var comparison = tabs.SelectedTab;
            ClickTabClose(tabs, 1);
            if (tabs.TabPages.Count != 3 || tabs.TabPages.Cast<TabPage>().Any(tab => tab.Tag == mergedView) || tabs.SelectedTab != comparison)
                throw new Exception("Closing an inactive tab changed the active tab or closed the wrong tab");
            ClickTabClose(tabs, tabs.SelectedIndex);
            if (tabs.TabPages.Count != 2 || tabs.TabPages.Contains(comparison)) throw new Exception("Close button did not close the comparison tab");
            ClickTabClose(tabs, 0);
            if (tabs.TabPages.Count != 2 || tabs.SelectedIndex != 0) throw new Exception("The merge tab no longer works as a pinned tab");
            if (Find<Button>(app, "탭 닫기") != null) throw new Exception("Old tab close toolbar button is still visible");
            Console.WriteLine("Close buttons on active and inactive tabs OK");

            string jfif = Path.Combine(later, "사진.JFIF");
            File.Copy(copies[2], jfif);
            var dropped = new DataObject(DataFormats.FileDrop, new[] { jfif, copies[4] });
            var drop = new DragEventArgs(dropped, 0, 0, 0, DragDropEffects.Copy, DragDropEffects.Copy);
            typeof(Control).GetMethod("OnDragDrop", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(rows, new object[] { drop });
            await Until(() => save.Enabled, "JFIF accepted on the drag-and-drop path");
            if (rows.Rows.Count != 2 || (string)rows.Rows[0].Cells["State"].Value != "병합 대기" || merge.IsWorking)
                throw new Exception("Dropping JFIF did not just stage the files");
            string missing = copies[4] + ".test-hidden";
            File.Move(copies[4], missing);
            try
            {
                save.PerformClick();
                await Until(() => save.Enabled, "Failed merge can be retried");
                if (rows.Rows.Count != 2) throw new Exception("Failed merge cleared its inputs");
                if (Find<Label>(merge, "01-spreadsheet_병합.pdf · 파일 5개 · 총 8쪽") == null)
                    throw new Exception("A failed merge replaced the latest successful result");
            }
            finally { File.Move(missing, copies[4]); }
            save.PerformClick();
            string nextMerge = Path.Combine(later, "사진_병합.pdf");
            await Until(() => tabs.TabPages.Count == 3, "New batch opens its result");
            if (rows.Rows.Count != 0 || Count(worker, nextMerge) != 4) throw new Exception("Second batch did not reset its first input or page list");
            var secondView = (DocumentView)tabs.SelectedTab.Tag;
            VerifyMergeDetails(secondView, new[] { "사진.JFIF 1쪽 1쪽", "05-three-pages.pdf 3쪽 2–4쪽" }, 1);
            tabs.SelectedIndex = 0;
            if (Find<Label>(merge, "사진_병합.pdf · 파일 2개 · 총 4쪽") == null)
                throw new Exception("A new success did not replace the previous summary");

            merge.AddFiles(new[] { jfif });
            if (!save.Enabled) throw new Exception("Merge must be available for a single input file");
            save.PerformClick();
            await Until(() => tabs.TabPages.Count == 4, "Single image produces a new PDF tab");
            var singleView = (DocumentView)tabs.SelectedTab.Tag;
            var single = Path.Combine(later, "사진_병합 (2).pdf");
            if (singleView.FilePath != single || rows.Rows.Count != 0 || Count(worker, single) != 1)
                throw new Exception("Single file merge produced the wrong output or left queued files");
            VerifyMergeDetails(singleView, new[] { "사진.JFIF 1쪽 1쪽" }, 0);
            if (Find<ListView>(secondView).Items.Count != 2) throw new Exception("New merge replaced another tab's files");
            ClickTabClose(tabs, tabs.SelectedIndex);
            tabs.SelectedIndex = 0;
            if (Find<Label>(merge, "사진_병합 (2).pdf · 파일 1개 · 총 1쪽") == null)
                throw new Exception("Recent merge does not show the single-file result");

            var longPdf = (string)worker.Run(new { op = "merge", anchor = Path.Combine(data, "18-pages.pdf"),
                files = Enumerable.Repeat(copies[4], 6).ToArray() })["path"];
            Invoke(app, "OpenPdf", longPdf);
            await Until(() => tabs.TabPages.Count == 4, "18-page PDF opens");
            var longView = (DocumentView)tabs.SelectedTab.Tag;
            if (!PressViewerKey(tabs, Keys.Right) || longView.Page != 1)
                throw new Exception("Arrow keys did not navigate a directly opened PDF");
            var zoom = Find<ComboBox>(longView);
            PressViewerKey(zoom, Keys.Down);
            if (longView.Page != 1) throw new Exception("Arrow keys in the zoom selector changed the PDF page");
            PressViewerKey(tabs, Keys.Left);
            var scroll = Find<VScrollBar>(longView);
            if (scroll == null || !scroll.Visible || Children(longView).Any(c => c.AccessibleName == "다음 썸네일 목록"))
                throw new Exception("Page list does not provide continuous scrolling");
            Checkbox(longView, 1).Checked = true;
            for (int i = 0; i < 36 && Find<CheckBox>(longView, "10쪽") == null; i++)
                SendMessage(Find<PictureBox>(scroll.Parent).Handle, 0x020A, new IntPtr(-120 << 16), IntPtr.Zero);
            Checkbox(longView, 10).Checked = true;
            var tenthThumbnail = Children(scroll.Parent).OfType<PictureBox>().First(picture => picture.AccessibleName == "10쪽 보기");
            await Until(() => tenthThumbnail.Image != null, "Scrolled-to thumbnail renders");
            typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tenthThumbnail, new object[] { EventArgs.Empty });
            if (longView.Page != 9) throw new Exception("Clicking the scrolled-to thumbnail did not open its page");
            scroll.Value = scroll.Maximum - scroll.LargeChange + 1;
            Checkbox(longView, 18).Checked = true;
            scroll.Value = scroll.Minimum;
            if (!Checkbox(longView, 1).Checked || !longView.SelectedPages.OrderBy(page => page).SequenceEqual(new[] { 0, 9, 17 }))
                throw new Exception("Pages selected across scroll positions were lost");
            await Until(() => Find<PictureBox>(scroll.Parent).Image != null, "Thumbnails render again on scroll back");
            Capture(app, Path.Combine(data, "continuous-pages.png"));
            Console.WriteLine("Single scrollbar, mouse wheel through page 10, and multi-page selection across 18 pages OK");
            Find<Button>(longView, "전체선택").PerformClick();
            if (longView.SelectedPages.Count() != 18) throw new Exception("Select all missed offscreen pages");
            scroll.Value = scroll.Maximum - scroll.LargeChange + 1;
            if (!Checkbox(longView, 18).Checked) throw new Exception("Offscreen selection did not restore its checkbox");
            Find<Button>(longView, "선택 해제").PerformClick();
            scroll.Value = 0;
            if (longView.SelectedPages.Any() || Checkbox(longView, 1).Checked)
                throw new Exception("Clear selection left selected pages");
            Console.WriteLine("Page select all and clear include offscreen pages OK");

            const string printer = "Microsoft Print to PDF";
            if (!PrinterSettings.InstalledPrinters.Cast<string>().Contains(printer))
            { Console.WriteLine("Virtual printer unavailable"); return; }
            var printed = Path.Combine(data, "spooled.pdf");
            using (var print = PrintJobs.Create(edited, 6))
            {
                var settings = print.PrinterSettings;
                settings.PrinterName = printer;
                settings.PrintToFile = true;
                settings.PrintFileName = printed;
                settings.FromPage = 2;
                settings.ToPage = 3;
                settings.PrintRange = PrintRange.SomePages;
                var counter = new PrintCounter();
                await Task.Run(() => PrintJobs.Send(print, edited, 6, worker, data, counter));
                if (!counter.Pages.SequenceEqual(new[] { 1, 2 })) throw new Exception("Print progress is incorrect");
            }
            await Until(() => File.Exists(printed) && new FileInfo(printed).Length > 0, "Windows virtual printer output");
            if (Count(worker, printed) != 2) throw new Exception("Incorrect virtual print output page count");
            await VerifyPrintMargins(worker, data, printer);
        }
    }

    static async Task VerifyPrintMargins(EngineClient worker, string data, string printer)
    {
        string source = Path.Combine(data, "print-margin-fixture.png");
        string pdf = Path.Combine(data, "print-margin-fixture.pdf");
        using (var image = new Bitmap(210, 297))
        {
            using (var graphics = Graphics.FromImage(image)) graphics.Clear(Color.Black);
            image.Save(source, System.Drawing.Imaging.ImageFormat.Png);
        }
        worker.Run(new { op = "prepare", path = source, @out = pdf });
        var edgeSizes = new List<int[]>();
        foreach (int? margin in new int?[] { null, 15, 10 })
        {
            string output = Path.Combine(data, "margins-" + (margin.HasValue ? margin.Value.ToString() : "standard") + ".pdf");
            using (var document = PrintJobs.Create(pdf, 1))
            {
                document.PrinterSettings.PrinterName = printer;
                document.PrinterSettings.PrintToFile = true;
                document.PrinterSettings.PrintFileName = output;
                document.DefaultPageSettings.PaperSize = document.PrinterSettings.PaperSizes.Cast<PaperSize>()
                    .First(paper => paper.Kind == PaperKind.A4);
                await Task.Run(() => PrintJobs.Send(document, pdf, 1, worker, data, new PrintCounter(), margin));
            }
            await Until(() => File.Exists(output) && new FileInfo(output).Length > 0, "Print margin test output");
            using (var result = worker.Render(output, 0, 594, data))
            {
                var columns = Enumerable.Range(0, result.Width).Where(x => result.GetPixel(x, result.Height / 2).R < 128).ToArray();
                var rows = Enumerable.Range(0, result.Height).Where(y => result.GetPixel(result.Width / 2, y).R < 128).ToArray();
                edgeSizes.Add(new[] { columns.First(), result.Width - 1 - columns.Last(), rows.First(), result.Height - 1 - rows.Last() });
            }
        }
        if (!edgeSizes[0].Zip(edgeSizes[1], (standard, narrow) => standard > narrow).All(smaller => smaller))
            throw new Exception("Narrow margins did not reduce all four edges in the virtual printout");
        // A4's aspect ratio leaves extra space on the top and bottom after fitting within the inset.
        if (edgeSizes[1].Take(2).Any(pixels => pixels < 29 || pixels > 32) ||
            edgeSizes[1].Skip(2).Any(pixels => pixels < 40 || pixels > 45))
            throw new Exception("A4 print did not retain the expected note margins: " + string.Join(",", edgeSizes[1]));
        if (edgeSizes[2].Take(2).Any(pixels => pixels < 19 || pixels > 22) ||
            edgeSizes[2].Skip(2).Any(pixels => pixels < 26 || pixels > 31))
            throw new Exception("A4 print ignored the custom 10 mm margin: " + string.Join(",", edgeSizes[2]));
        Console.WriteLine("Narrow margins reduce all four edges: " + string.Join(",", edgeSizes[0]) + " -> " + string.Join(",", edgeSizes[1]));
        Console.WriteLine("Custom 10 mm A4 margins: " + string.Join(",", edgeSizes[2]));
    }

    static bool PressViewerKey(Control target, Keys key)
    {
        var message = Message.Create(target.Handle, 0x0100, (IntPtr)key, IntPtr.Zero);
        return target.PreProcessMessage(ref message);
    }

    static async Task VerifyViewerRotation(TabControl tabs, DocumentView document)
    {
        var canvas = Children(document).OfType<PictureBox>().Single(p => p.Dock == DockStyle.Fill);
        await Until(() => canvas.Image != null, "Rotation page ready");
        var original = canvas.Image.Size;
        Find<Button>(document, "↷ 오른쪽 회전").PerformClick();
        if (canvas.Image.Width != original.Height || canvas.Image.Height != original.Width || document.Page != 0)
            throw new Exception("Rotate right button did not rotate current page");
        if (!PressViewerKey(tabs, Keys.Control | Keys.Shift | Keys.Left) || canvas.Image.Size != original)
            throw new Exception("Rotate left shortcut failed");
        if (!PressViewerKey(tabs, Keys.Control | Keys.Shift | Keys.Right) || canvas.Image.Width != original.Height)
            throw new Exception("Rotate right shortcut failed");
        for (int turn = 0; turn < 3; turn++) Find<Button>(document, "↷ 오른쪽 회전").PerformClick();
        if (canvas.Image.Size != original) throw new Exception("Four rotations did not restore orientation");
        Find<Button>(document, "↶ 왼쪽 회전").PerformClick();
        var previous = canvas.Image;
        document.Navigate(1);
        await Until(() => canvas.Image != previous, "Another page after rotation");
        previous = canvas.Image;
        document.Navigate(0);
        await Until(() => canvas.Image != previous, "Return to rotated page");
        if (canvas.Image.Width != original.Height || canvas.Image.Height != original.Width)
            throw new Exception("Navigation lost per-page rotation");
        Find<Button>(document, "↷ 오른쪽 회전").PerformClick();
        Console.WriteLine("Rotation buttons, shortcuts, full turn and per-page persistence OK");
    }

    static async Task VerifySharpZoom(TabControl tabs, DocumentView document)
    {
        var zoom = Find<ComboBox>(document);
        var sharp = Find<CheckBox>(document, "선명하게");
        var canvas = Children(document).OfType<PictureBox>().Single(p => p.Dock == DockStyle.Fill);
        int original = Math.Max(canvas.Image.Width, canvas.Image.Height);
        for (int step = 0; step < 10; step++) PressViewerKey(tabs, Keys.Add);
        if (zoom.Text != "400%" || sharp == null || document.Page != 0)
            throw new Exception("Enlarged zoom range or sharp view option is missing");
        await Until(() => Math.Max(canvas.Image.Width, canvas.Image.Height) >= original * 2, "400% renders at increased resolution");
        sharp.Checked = false;
        await Until(() => Math.Max(canvas.Image.Width, canvas.Image.Height) == original, "Turning off sharp view restores standard resolution");
        sharp.Checked = true;
        zoom.SelectedIndex = zoom.Items.IndexOf("맞춤");
    }

    static void VerifyViewerZoom(MainWindow app, TabControl tabs, DocumentView document)
    {
        var zoom = Find<ComboBox>(document);
        var page = Children(document).OfType<PictureBox>().Single(picture => picture.Dock == DockStyle.Fill);
        Point overPage = page.PointToScreen(new Point(page.Width / 2, page.Height / 2));
        if (!PressViewerKey(tabs, Keys.Shift | Keys.Oemplus) || zoom.Text != "125%" || page.Dock == DockStyle.Fill || document.Page != 0)
            throw new Exception("Plus did not zoom into the current PDF page");
        int zoomedWidth = page.Width;
        if (!PressViewerKey(tabs, Keys.Subtract) || zoom.Text != "맞춤" || page.Dock != DockStyle.Fill)
            throw new Exception("Number-pad minus did not return to fit");
        if (!PressViewerKey(tabs, Keys.OemMinus) || zoom.Text != "80%" || page.Dock == DockStyle.Fill || page.Width >= zoomedWidth)
            throw new Exception("Minus did not zoom out below fit");
        if (!PressViewerKey(tabs, Keys.Add) || zoom.Text != "맞춤") throw new Exception("Number-pad plus did not return to fit");

        // Send a wheel message through the application's normal pre-dispatch filter.
        var filter = (IMessageFilter)app;
        if (ViewerWheel(filter, tabs, overPage, 120, false) || zoom.Text != "맞춤") throw new Exception("A plain wheel event zoomed the PDF");
        if (!ViewerWheel(filter, tabs, overPage, 60, true) || zoom.Text != "맞춤" ||
            !ViewerWheel(filter, tabs, overPage, 60, true) || zoom.Text != "125%") throw new Exception("Ctrl+wheel did not zoom in one step");
        if (!ViewerWheel(filter, tabs, overPage, -120, true) || zoom.Text != "맞춤" || document.Page != 0)
            throw new Exception("Ctrl+wheel did not zoom out on the same PDF page");
        Console.WriteLine("Plus, minus, and Ctrl+wheel update zoom and the displayed page size OK");
    }

    static void VerifyMergeDetails(DocumentView document, string[] expected, int firstPage)
    {
        var toggle = Find<Button>(document, "파일별 장수 ▸");
        var files = Find<ListView>(document);
        if (toggle == null || files == null || files.Visible) throw new Exception("File page counts must start collapsed");
        toggle.PerformClick();
        var displayed = files.Items.Cast<ListViewItem>().Select(item => string.Join(" ",
            item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(subItem => subItem.Text)));
        if (!files.Visible || !displayed.SequenceEqual(expected) || files.Activation != ItemActivation.OneClick)
            throw new Exception("Merged tab lists incorrect page counts or ranges");
        int entry = files.Items.Cast<ListViewItem>().ToList().FindIndex(item => (int)item.Tag == firstPage);
        files.Items[entry].Selected = true;
        typeof(ListView).GetMethod("OnItemActivate", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(files, new object[] { EventArgs.Empty });
        if (document.Page != firstPage) throw new Exception("Activating the file row did not jump to its first page");
        Console.WriteLine("Merged tab shows ordered file page counts and opens the first page of each file OK");
    }

    static void VerifyTabWheel(MainWindow app, TabControl tabs)
    {
        var filter = (IMessageFilter)app;
        var bounds = tabs.GetTabRect(0);
        var pointer = tabs.PointToScreen(new Point(bounds.Left + 20, bounds.Top + bounds.Height / 2));
        if (ViewerWheel(filter, tabs, pointer, -120, false))
            throw new Exception("Tab wheel was consumed without overflow");
        var original = tabs.SelectedTab;
        var added = Enumerable.Range(1, 12).Select(index => new TabPage("Test " + index)).ToArray();
        tabs.TabPages.AddRange(added);
        var last = added.Last();
        int before = tabs.GetTabRect(tabs.TabCount - 1).Left;
        if (ViewerWheel(filter, tabs, pointer, -60, false) == false ||
            tabs.GetTabRect(tabs.TabCount - 1).Left != before ||
            !ViewerWheel(filter, tabs, pointer, -60, false) ||
            tabs.GetTabRect(tabs.TabCount - 1).Left >= before || tabs.SelectedTab != original)
            throw new Exception("Wheel did not move overflowing tabs to the right without changing selection");
        for (int i = 0; i < added.Length; i++) ViewerWheel(filter, tabs, pointer, -120, false);
        if (tabs.GetTabRect(tabs.TabCount - 1).Left >= tabs.ClientSize.Width || tabs.SelectedTab != original)
            throw new Exception("Last tab did not scroll into view");
        for (int i = 0; i < added.Length; i++) ViewerWheel(filter, tabs, pointer, 120, false);
        if (tabs.GetTabRect(0).Left != bounds.Left || tabs.SelectedTab != original)
            throw new Exception("Wheel did not return to the first tab");
        foreach (var tab in added) tab.Dispose();
        Console.WriteLine("Tab wheel reaches both ends without changing the active tab OK");
    }

    static bool ViewerWheel(IMessageFilter filter, Control target, Point screenPoint, int delta, bool control)
    {
        int location = (screenPoint.X & 0xffff) | (screenPoint.Y << 16);
        var message = Message.Create(target.Handle, 0x020a, new IntPtr((delta << 16) | (control ? 0x0008 : 0)), new IntPtr(location));
        return filter.PreFilterMessage(ref message);
    }

    static void VerifyButtonPaint()
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using (var host = new Panel { BackColor = Theme.Surface })
        using (var button = Theme.Button("병합하기", true))
        {
            host.Controls.Add(button);
            button.Size = new Size(140, 40);
            var mouse = new MouseEventArgs(MouseButtons.Left, 1, 15, 15, 0);
            string[] states = { "initial", "hovered", "pressed", "released", "disabled" };
            foreach (string state in states)
            {
                if (state == "hovered") typeof(Control).GetMethod("OnMouseEnter", flags).Invoke(button, new object[] { EventArgs.Empty });
                if (state == "pressed") typeof(Control).GetMethod("OnMouseDown", flags).Invoke(button, new object[] { mouse });
                if (state == "released") typeof(Control).GetMethod("OnMouseUp", flags).Invoke(button, new object[] { mouse });
                if (state == "disabled") button.Enabled = false;
                using (var frame = new Bitmap(button.Width, button.Height))
                using (var graphics = Graphics.FromImage(frame))
                {
                    graphics.Clear(Color.Black);
                    using (var paint = new PaintEventArgs(graphics, button.ClientRectangle))
                        typeof(Control).GetMethod("OnPaint", flags).Invoke(button, new object[] { paint });
                    foreach (var corner in new[] { new Point(0, 0), new Point(frame.Width - 1, 0), new Point(0, frame.Height - 1),
                        new Point(frame.Width - 1, frame.Height - 1) })
                        if (frame.GetPixel(corner.X, corner.Y).ToArgb() != host.BackColor.ToArgb())
                            throw new Exception("Button did not repaint its background on a blank surface: " + state);
                }
            }
        }
        Console.WriteLine("Button paint covers the background through all pointer and disabled states OK");
    }

    static void ClickGridCell(DataGridView grid, string column, int row)
    {
        typeof(DataGridView).GetMethod("OnCellClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(grid,
            new object[] { new DataGridViewCellEventArgs(grid.Columns[column].Index, row) });
    }

    static void DragGridRow(DataGridView grid, int from, int after)
    {
        var bounds = grid.GetRowDisplayRectangle(after, true);
        var target = grid.PointToScreen(new Point(bounds.Left + 30, bounds.Bottom - 4));
        DropGridRow(grid, from, target, DragDropEffects.Move);
    }

    static void DropGridRow(DataGridView grid, int from, Point target, DragDropEffects expected)
    {
        var dragging = grid.GetType().GetField("dragged", BindingFlags.Instance | BindingFlags.NonPublic);
        var args = new DragEventArgs(new DataObject("JinPDF.MergeRow", "row"), 0, target.X, target.Y, DragDropEffects.Move, DragDropEffects.None);
        dragging.SetValue(grid, grid.Rows[from]);
        try
        {
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(Control).GetMethod("OnDragOver", flags).Invoke(grid, new object[] { args });
            if (args.Effect != expected) throw new Exception("The file list used the wrong action for an internal row drag");
            typeof(Control).GetMethod("OnDragDrop", flags).Invoke(grid, new object[] { args });
        }
        finally { dragging.SetValue(grid, null); }
    }

    static CheckBox Checkbox(DocumentView view, int page)
    {
        var box = Find<CheckBox>(view, page + "쪽");
        if (box == null) throw new Exception("Page " + page + " was not available at its scroll position");
        return box;
    }

    static void ClickTabClose(TabControl tabs, int index)
    {
        var tab = tabs.GetTabRect(index);
        var point = new IntPtr((tab.Right - 15) | ((tab.Top + tab.Height / 2) << 16));
        SendMessage(tabs.Handle, 0x0201, new IntPtr(1), point);
        SendMessage(tabs.Handle, 0x0202, IntPtr.Zero, point);
    }

    static void Capture(Form app, string path)
    {
        using (var image = new Bitmap(app.Width, app.Height))
        {
            app.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            image.Save(path);
        }
    }

    sealed class PrintCounter : IProgress<int>
    {
        public readonly List<int> Pages = new List<int>();
        public void Report(int page) { Pages.Add(page); }
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Specify a writable, empty test directory.");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string data = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(data);
        Environment.SetEnvironmentVariable("JINPDF_TEMP", data);
        int result = 1;
        var app = new MainWindow(new string[0]);
        var watch = Stopwatch.StartNew();
        app.Shown += async delegate {
            Console.WriteLine("Window shown in " + watch.ElapsedMilliseconds + "ms");
            try { await Run(app, data); result = 0; }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { Application.ExitThread(); }
        };
        Application.Run(app);
        return result;
    }
}
