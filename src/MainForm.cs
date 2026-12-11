// Programmfenster (deutsch).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace WmfConverter
{
    public class MainForm : Form
    {
        readonly float S; // DPI scale factor for hard-coded pixel sizes

        ListView list;
        RadioButton rbColor, rbGray, rbBw, rbDither, rbSpot, rbSpotDither;
        NumericUpDown numPrinterDpi;
        ComboBox cbDither; Label lblDither;
        FluentSlider tbDetail; Label lblDetail, lblDetailCoarse, lblDetailFine;
        // three clearly different rasters (the two error-diffusion variants looked the same and were dropped;
        // a saved one opens as "Gleichmäßig")
        static readonly string[] DitherNames = {
            "Gleichmäßig, ohne Muster (empfohlen)",
            "Geordnet (Bayer) - regelmäßiges Gitter",
            "Punktraster (Halbton) - Punktgruppen" };
        static readonly DitherMethod[] DitherValues = { DitherMethod.BlueNoise, DitherMethod.Bayer, DitherMethod.Halftone };
        FluentSlider tbThreshold; Label lblThresholdVal; CheckBox chkInvert;
        CheckBox chkVector, chkSeparate, chkMix, chkOfficeVector; NumericUpDown numColors; Label lblColors;
        ComboBox cbMaterial; FlowLayoutPanel inkRow; Button btnAddInk;
        readonly List<CheckBox> inkChecks = new List<CheckBox>();
        RadioButton rbDpiImage, rbWidthMm;
        NumericUpDown numWidthMm;
        RadioButton rbOutSame, rbOutFolder; TextBox txtOut; Button btnBrowseOut;
        Button btnAddFiles, btnAddFolder, btnRemove, btnClear, btnConvert;
        ComboBox cbPpt;
        PreviewCanvas preview, origView; Bitmap origBmp; string origPath; Label lblInfo; FluentProgress progress; Label lblStatus;
        System.Windows.Forms.Timer previewTimer;
        // simple view: presets, advanced settings toggle, needed ribbons, open folder
        ComboBox cbPreset; Button btnAdvanced; Form advForm; Label lblPresetHint;
        FlowLayoutPanel saveRow, simpleDetailRow;   // settings on the main tab, built together with the others
        FlowLayoutPanel needRow; Button btnOpenFolder, btnReset;
        // cropping: checkbox "Weiße Ränder abschneiden", and a rectangle dragged in the preview
        CheckBox chkAutoCrop;
        Job previewJob; RectangleF previewSource = new RectangleF(0, 0, 1, 1);
        // preview tools: crop / pick white / pick black / zoom, and the picture sliders
        enum ToolMode { None, Crop, PickWhite, PickBlack }
        ToolMode mode = ToolMode.None;
        FlowLayoutPanel toolRow, zoomRow, adjustRow;     // toolRow: under the original; zoomRow: under the result
        ViewsPanel views; Panel viewsHost, popPlaceholder; Form popForm; Button btnPopOut;
        SplitContainer split; double splitFrac = 0.45;
        Card simpleCard; TableLayoutPanel simpleTable;   // settings: in the left column under the file list
        Rectangle popBounds = Rectangle.Empty; bool popMax;
        Button btnCrop, btnResetCrop, btnPickWhite, btnPickBlack, btnZoomOut, btnZoomIn, btnZoomFit, btnModeOk, btnModeCancel, btnResetAdjust;
        Label lblModeHint, lblContrastVal, lblDetailsVal; Panel swWhite, swBlack;
        FluentSlider tbContrast, tbDetails;
        bool loadingJob;
        // view: the last result (with the real ribbon colors), drawn fitted or zoomed
        byte[] viewWmf; int viewPxW, viewPxH, viewBg; Job viewJob;
        Bitmap viewBmp; Point viewBmpPos; int viewGen;
        int zoomStep;                                   // 0 = whole picture, n = 2^n times larger
        PointF viewCenter = new PointF(0.5f, 0.5f);     // picture point (fractions) in the middle of the view
        System.Windows.Forms.Timer viewTimer;
        // dragging in the preview: 1 = pan, 2 = draw a new crop box, 3 = move it, 10.. = resize at a handle
        int dragKind; Point dragStart; RectangleF dragBox0; PointF dragCenter0;
        RectangleF cropBox;                             // crop being edited (fractions of the source)
        string lastOutput;
        bool applyingPreset, syncingPreset;
        static readonly Color HintColor = Fluent.TextSecondary;
        static readonly Color PageColor = Fluent.Page;   // window background (Windows 11 style)
        static readonly Color AccentColor = Fluent.Accent;
        static readonly string[] PresetNames = {
            "Scharfe Farbflächen (Logos, Schrift, Symbole)",
            "Mit Abstufungen (Fotos, Schatten, Verläufe)",
            "Eigene Einstellungen (unter „Erweiterte Einstellungen“)" };

        readonly HashSet<string> listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly object previewLock = new object();
        readonly string tempRoot = Path.Combine(Path.GetTempPath(), "WmfConverter_" + Guid.NewGuid().ToString("N"));
        int previewGen;
        string cachePath; LoadedImage cache;
        bool converting;
        int pptBusy;
        bool loadingSettings;
        bool? vectorBeforeSpot;

        static readonly string SettingsFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WmfConverter", "einstellungen.txt");

        public MainForm()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) S = g.DpiX / 96f;

            Text = "WMF-Konverter V" + Program.VersionText;
            Font = new Font(Fluent.FontName(false), 10f);   // Windows 11 font (Segoe UI on Windows 10)
            ForeColor = Fluent.Text;
            BackColor = PageColor;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(P(1320), P(880));
            Rectangle wa0 = Screen.FromPoint(Cursor.Position).WorkingArea;
            if (wa0.Width * 0.85 > Width && wa0.Height * 0.85 > Height)
                Size = new Size((int)(wa0.Width * 0.85), (int)(wa0.Height * 0.85));
            MinimumSize = new Size(P(1000), P(640));
            // never larger than the screen (laptops with 150 % scaling): then start maximised
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            MinimumSize = new Size(Math.Min(MinimumSize.Width, wa.Width), Math.Min(MinimumSize.Height, wa.Height));
            if (Width > wa.Width || Height > wa.Height)
            {
                Size = new Size(Math.Min(Width, wa.Width), Math.Min(Height, wa.Height));
                WindowState = FormWindowState.Maximized;
            }
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            BuildUi();
            LoadSettings();
            SyncPreset();

            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;

            previewTimer = new System.Windows.Forms.Timer();
            previewTimer.Interval = 300;
            previewTimer.Tick += delegate { previewTimer.Stop(); StartPreview(); };

            UpdateEnabled();
        }

        int P(int px) { return (int)Math.Round(px * S); }

        void BuildUi()
        {
            SuspendLayout();

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.Padding = new Padding(P(10));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // simple settings
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // advanced settings (hidden by default)
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));   // status + buttons
            Controls.Add(root);

            // ---- oben: Liste (links) + Vorschau (rechts) ----
            split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Vertical;
            root.Controls.Add(split, 0, 0);

            split.BackColor = PageColor;
            split.SplitterWidth = P(10);
            Card gbFiles = new Card("Dateien  –  hierher ziehen", TitleFont(), P(12), P(30));
            new ToolTip().SetToolTip(gbFiles, "Bilder, SVG, WMF/EMF, PowerPoint, Word und PDF");
            gbFiles.Dock = DockStyle.Fill;
            split.Panel1.Controls.Add(gbFiles);

            list = new ListView();
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.AllowDrop = true;
            list.BorderStyle = BorderStyle.FixedSingle;
            list.Columns.Add("Datei", P(260));
            list.Columns.Add("Status", P(200));
            list.Columns.Add("Ordner", P(300));
            list.DragEnter += OnDragEnter;
            list.DragDrop += OnDragDrop;
            list.SelectedIndexChanged += delegate { OnJobSelected(); SchedulePreview(); };
            list.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) RemoveSelected(); };

            FlowLayoutPanel fileButtons = new FlowLayoutPanel();
            fileButtons.Dock = DockStyle.Top;
            fileButtons.AutoSize = true;
            fileButtons.WrapContents = true;
            btnAddFiles = MakeButton("Dateien hinzufügen...", delegate { AddFilesDialog(); });
            btnAddFolder = MakeButton("Ordner hinzufügen...", delegate { AddFolderDialog(); });
            btnRemove = MakeButton("Entfernen", delegate { RemoveSelected(); });
            btnClear = MakeButton("Liste leeren", delegate { ClearList(); });
            Label lblPpt = new Label();
            lblPpt.Text = "PowerPoint:";
            lblPpt.AutoSize = true;
            lblPpt.Margin = new Padding(P(12), P(7), 0, 0);
            cbPpt = new ComboBox();
            cbPpt.DropDownStyle = ComboBoxStyle.DropDownList;
            cbPpt.Items.AddRange(new object[] { "Ganze Folie als ein Bild", "Jedes Objekt einzeln" });
            cbPpt.SelectedIndex = 0;
            cbPpt.Width = P(190);
            cbPpt.Margin = new Padding(P(3), P(4), P(3), 0);
            new ToolTip().SetToolTip(cbPpt, "Gilt für PowerPoint-Dateien, die danach hinzugefügt werden.\n" +
                "Ganze Folie: alles auf einer Folie wird eine WMF.\nJedes Objekt einzeln: jedes Bild/Textfeld/jede Form wird eine eigene WMF.");
            fileButtons.Controls.AddRange(new Control[] { btnAddFiles, btnAddFolder, btnRemove, btnClear, lblPpt, cbPpt });

            gbFiles.Controls.Add(list);
            gbFiles.Controls.Add(fileButtons);

            Card gbPreview = new Card("Vorschau", TitleFont(), P(12), P(30));
            gbPreview.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(gbPreview);

            preview = new PreviewCanvas();
            preview.Dock = DockStyle.Fill;
            preview.BackColor = Color.FromArgb(228, 228, 228);
            origView = new PreviewCanvas();
            origView.Dock = DockStyle.Fill;
            origView.BackColor = Color.FromArgb(228, 228, 228);
            origView.Resize += delegate { origView.Invalidate(); };
            origView.MouseDown += OnOrigMouseDown;
            origView.MouseMove += OnOrigMouseMove;
            origView.MouseUp += OnOrigMouseUp;
            origView.Paint += OnOrigPaint;
            origView.DoubleClick += delegate { if (mode == ToolMode.None) TogglePopOut(); };
            preview.DoubleClick += delegate { if (mode == ToolMode.None) TogglePopOut(); };
            viewTimer = new System.Windows.Forms.Timer();
            viewTimer.Interval = 90;
            viewTimer.Tick += delegate { viewTimer.Stop(); RenderView(); };
            preview.Resize += delegate { ClampCenter(); viewTimer.Stop(); viewTimer.Start(); };
            preview.MouseDown += OnPreviewMouseDown;
            preview.MouseMove += OnPreviewMouseMove;
            preview.MouseUp += OnPreviewMouseUp;
            preview.MouseWheel += OnPreviewWheel;
            preview.Paint += OnPreviewPaint;
            BuildPreviewTools();
            // left: the original (crop and white/black point are chosen there); right: the result as it is printed.
            // Side by side or one above the other - whichever shows the pictures larger.
            views = new ViewsPanel();
            views.Dock = DockStyle.Fill;
            views.Gap = P(10);
            views.Aspect = delegate
            {
                if (origBmp != null) return (double)origBmp.Width / origBmp.Height;
                if (viewPxW > 0 && viewPxH > 0) return (double)viewPxW / viewPxH;
                return 1.0;
            };
            views.A = MakePane("Original", origView, toolRow);
            views.B = MakePane("Ergebnis (so wird gedruckt)", preview, zoomRow);
            views.Controls.Add(views.A); views.Controls.Add(views.B);
            views.A.Resize += delegate { lblModeHint.MaximumSize = new Size(Math.Max(P(120), views.A.Width - P(20)), 0); };
            viewsHost = new Panel();
            viewsHost.Dock = DockStyle.Fill;
            viewsHost.Controls.Add(views);
            // shown in the main window while the preview is in its own window
            popPlaceholder = new Panel();
            popPlaceholder.Dock = DockStyle.Fill;
            popPlaceholder.Visible = false;
            Label ph = MakeLabel("Die Vorschau ist im eigenen Fenster.");
            ph.Font = new Font(Font.FontFamily, Font.Size + 1f, FontStyle.Bold);
            Button phBack = MakeButton("Zurück ins Hauptfenster", delegate { TogglePopOut(); });
            FlowLayoutPanel phRow = new FlowLayoutPanel();
            phRow.AutoSize = true; phRow.FlowDirection = FlowDirection.TopDown; phRow.WrapContents = false;
            phRow.Controls.Add(ph); phRow.Controls.Add(phBack);
            popPlaceholder.Controls.Add(phRow);
            popPlaceholder.Resize += delegate { phRow.Location = new Point(Math.Max(0, (popPlaceholder.Width - phRow.Width) / 2), Math.Max(0, (popPlaceholder.Height - phRow.Height) / 2)); };
            viewsHost.Controls.Add(popPlaceholder);

            lblInfo = new Label();
            lblInfo.Dock = DockStyle.Bottom;
            lblInfo.AutoSize = false;
            lblInfo.Height = P(44);
            lblInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblInfo.Text = "Bild hinzufügen, um eine Vorschau zu sehen.";

            // the ribbons this print needs, big and with color swatches
            needRow = new FlowLayoutPanel();
            needRow.Dock = DockStyle.Bottom;
            needRow.AutoSize = true;
            needRow.WrapContents = true;
            needRow.Padding = new Padding(0, P(4), 0, P(2));

            // docked from the bottom up in reverse order: tools right under the picture, ribbons at the bottom
            gbPreview.Controls.Add(viewsHost);
            gbPreview.Controls.Add(adjustRow);
            gbPreview.Controls.Add(lblInfo);
            gbPreview.Controls.Add(needRow);

            // ---- Mitte: Einstellungen ----
            TableLayoutPanel opts = new TableLayoutPanel();
            opts.Dock = DockStyle.Fill;
            opts.AutoSize = true;
            opts.ColumnCount = 3;
            opts.RowCount = 1;
            opts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
            opts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));
            opts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35f));
            opts.Margin = new Padding(0, P(6), 0, 0);
            // the advanced settings live in their own window (button "Erweiterte Einstellungen..."),
            // so the file list and the preview always keep their size
            opts.Dock = DockStyle.None;
            opts.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BuildAdvancedWindow(opts);

            // Ausgabefarben: the two ribbon modes (for the MAX printer) first, then the others
            FlowLayoutPanel fColors = NewStack();
            rbSpot = MakeRadio("Farbbänder: scharfe Flächen", true);
            rbSpotDither = MakeRadio("Farbbänder: mit Abstufungen", false);
            Label lblOther = MakeLabel("Für andere Programme:");
            lblOther.ForeColor = HintColor;
            lblOther.Margin = new Padding(P(3), P(10), P(3), P(1));
            rbColor = MakeRadio("Farbe", false);
            rbGray = MakeRadio("Graustufen", false);
            rbBw = MakeRadio("S/W scharf", false);
            rbDither = MakeRadio("S/W gerastert", false);
            TableLayoutPanel others = new TableLayoutPanel();
            others.AutoSize = true; others.ColumnCount = 2; others.RowCount = 2; others.Margin = new Padding(0);
            others.Controls.Add(rbColor, 0, 0); others.Controls.Add(rbGray, 1, 0);
            others.Controls.Add(rbBw, 0, 1); others.Controls.Add(rbDither, 1, 1);
            FlowLayoutPanel thrRow = NewRow();
            Label lblThr = MakeLabel("Hell/Dunkel-Grenze:");
            tbThreshold = new FluentSlider();
            tbThreshold.Minimum = 1; tbThreshold.Maximum = 254; tbThreshold.Value = 128;
            tbThreshold.TickFrequency = 16; tbThreshold.SmallChange = 1; tbThreshold.LargeChange = 16;
            tbThreshold.Width = P(120);
            tbThreshold.AutoSize = false; tbThreshold.Height = P(32);
            lblThresholdVal = MakeLabel("128");
            lblThresholdVal.Width = P(34); lblThresholdVal.AutoSize = false;
            tbThreshold.ValueChanged += delegate { lblThresholdVal.Text = tbThreshold.Value.ToString(); SchedulePreview(); };
            thrRow.Controls.AddRange(new Control[] { lblThr, tbThreshold, lblThresholdVal });
            chkInvert = new CheckBox();
            chkInvert.Text = "Invertieren (Negativ)";
            chkInvert.AutoSize = true;
            chkInvert.CheckedChanged += delegate { SchedulePreview(); };
            FlowLayoutPanel ditherRow = NewRow();
            lblDither = MakeLabel("Raster:");
            cbDither = new ComboBox();
            cbDither.DropDownStyle = ComboBoxStyle.DropDownList;
            cbDither.Width = P(230);
            cbDither.Items.AddRange(DitherNames);
            cbDither.SelectedIndex = 0;
            cbDither.SelectedIndexChanged += delegate { SchedulePreview(); };
            ditherRow.Controls.AddRange(new Control[] { lblDither, cbDither });
            FlowLayoutPanel detailRow = NewRow();
            lblDetail = MakeLabel("");
            lblDetailCoarse = MakeLabel("grob");
            tbDetail = new FluentSlider();
            tbDetail.Minimum = 1; tbDetail.Maximum = 5; tbDetail.Value = 3;
            tbDetail.TickFrequency = 1; tbDetail.SmallChange = 1; tbDetail.LargeChange = 1;
            tbDetail.Width = P(110);
            tbDetail.AutoSize = false; tbDetail.Height = P(32);
            tbDetail.ValueChanged += delegate { SchedulePreview(); };
            lblDetailFine = MakeLabel("fein");
            detailRow.Controls.AddRange(new Control[] { lblDetail, lblDetailCoarse, tbDetail, lblDetailFine });
            new ToolTip().SetToolTip(tbDetail,
                "Grob: glatter, Flächen voller, Rauschen und kleine Flecken verschwinden.\n" +
                "Fein: folgt dem Bild genauer, kleine Details bleiben, Raster feiner.");
            fColors.Controls.AddRange(new Control[] { rbSpot, rbSpotDither, lblOther, others, chkInvert });
            opts.Controls.Add(Group("Ausgabefarben", fColors), 0, 0);
            FlowLayoutPanel fRaster = NewStack();
            fRaster.Controls.AddRange(new Control[] { thrRow, ditherRow });   // detail: on the main tab
            opts.Controls.Add(Group("Raster", fRaster), 1, 0);

            // Vektor & Druckfarben
            FlowLayoutPanel fVec = NewStack();
            chkVector = new CheckBox();
            chkVector.Text = "Vektorformen - in jeder Größe scharf";
            chkVector.AutoSize = true;
            FlowLayoutPanel colRow = NewRow();
            lblColors = MakeLabel("Anzahl Farben:");
            numColors = MakeNumber(2, 16, 8, 0);
            numColors.Width = P(55);
            colRow.Controls.AddRange(new Control[] { lblColors, numColors });

            cbMaterial = new ComboBox();
            cbMaterial.DropDownStyle = ComboBoxStyle.DropDownList;
            cbMaterial.Width = P(140);
            foreach (Ink ink in Ink.Foils) cbMaterial.Items.Add(ink);   // Lighthouse foils (order sheet)
            cbMaterial.Items.Add("Andere Farbe...");
            cbMaterial.SelectedIndex = 0;   // Weiß
            cbMaterial.SelectedIndexChanged += delegate { OnMaterialChanged(); };

            inkRow = NewRow();
            inkRow.WrapContents = true;
            foreach (Ink ink in Ink.All)
                AddInkCheck(ink, ink.Name != "orange");
            btnAddInk = MakeButton("Eigene Farbe...", delegate { AddCustomInk(); });
            btnAddInk.Margin = new Padding(P(3), 0, P(3), 0);
            inkRow.Controls.Add(btnAddInk);

            chkSeparate = new CheckBox();
            chkSeparate.Text = "Zusätzlich eine Datei pro Farbband";
            new ToolTip().SetToolTip(chkSeparate, "Nur nötig, falls Lighthouse die Farben nicht selbst trennt:\n" +
                "dann gibt es zusätzlich _rot, _schwarz, ... als einzelne Dateien.");
            chkSeparate.AutoSize = true;
            chkMix = new CheckBox();
            chkMix.Text = "Farben mischen (Zwischentöne)";
            chkMix.AutoSize = true;
            chkMix.Checked = true;
            chkMix.CheckedChanged += delegate { SchedulePreview(); };
            new ToolTip().SetToolTip(chkMix, "Farbtöne zwischen zwei Farbbändern werden als Punkte beider Farbbänder gedruckt:\n" +
                "ein Verlauf Rot → Gelb wird ein fließender Übergang statt einer harten Kante.\n" +
                "Dunkle Farbtöne (z. B. Dunkelrot, Braun) bekommen zusätzlich schwarze Punkte und bleiben so dunkel.");
            chkOfficeVector = new CheckBox();
            chkOfficeVector.Text = "PowerPoint/Word: Text und Formen\nals Vektor übernehmen (gestochen scharf)";
            chkOfficeVector.AutoSize = true;
            chkOfficeVector.Checked = true;
            new ToolTip().SetToolTip(chkOfficeVector, "Text, Formen und Linien aus PowerPoint und Word bleiben exakte Vektorflächen.\n" +
                "Nur Bilder darin werden gerastert. Gilt für Dateien, die danach hinzugefügt werden.");
            fVec.Controls.AddRange(new Control[] { chkOfficeVector, chkVector, colRow });
            opts.Controls.Add(Group("Weitere Optionen", fVec), 2, 0);
            chkVector.CheckedChanged += delegate
            {
                if (chkVector.Checked && rbDither.Checked) rbBw.Checked = true;
                UpdateEnabled(); SchedulePreview();
            };
            numColors.ValueChanged += delegate { SchedulePreview(); };

            // Drucker-Auflösung, Größe
            rbDpiImage = MakeRadio("wie in der Vorlage", false);
            rbWidthMm = MakeRadio("Breite:", true);
            numWidthMm = MakeNumber(1, 5000, 50, 1);
            FlowLayoutPanel pdRow = NewRow();
            numPrinterDpi = MakeNumber(100, 1200, 300, 0);
            numPrinterDpi.Width = P(60);
            numPrinterDpi.ValueChanged += delegate { SchedulePreview(); };
            pdRow.Controls.AddRange(new Control[] { MakeLabel("Drucker:"), numPrinterDpi, MakeLabel("dpi  (MAX: 300, nicht ändern)") });
            fVec.Controls.Add(pdRow);
            Button btnLooks = MakeButton("Echte Farbbandfarben...", delegate { ShowRibbonColors(); });
            btnLooks.Margin = new Padding(P(3), P(8), P(3), P(3));
            new ToolTip().SetToolTip(btnLooks, "Wie Ihre Farbbänder wirklich aussehen - danach werden die Farben zugeordnet und die Vorschau gezeigt.");
            fVec.Controls.Add(btnLooks);

            // Speichern
            FlowLayoutPanel fOut = NewStack();
            rbOutSame = MakeRadio("Gleicher Ordner wie die Quelldatei", true);
            rbOutFolder = MakeRadio("Diesen Ordner:", false);
            FlowLayoutPanel outRow = NewRow();
            txtOut = new TextBox();
            txtOut.Width = P(220);
            txtOut.TextChanged += delegate { if (txtOut.Focused) rbOutFolder.Checked = true; };
            btnBrowseOut = MakeButton("Wählen...", delegate { BrowseOut(); });
            outRow.Controls.AddRange(new Control[] { txtOut, btnBrowseOut });
            new ToolTip().SetToolTip(txtOut, "Gleichnamige .wmf-Dateien in diesem Ordner werden überschrieben.");
            saveRow = NewRow();
            rbOutSame.Text = "Gleicher Ordner wie die Datei";
            rbOutFolder.Margin = new Padding(P(10), P(3), P(3), P(2));
            saveRow.Controls.AddRange(new Control[] { rbOutSame, rbOutFolder, txtOut, btnBrowseOut, chkSeparate });
            chkSeparate.Margin = new Padding(P(3), P(4), P(3), P(2));
            detailRow.Controls.Add(chkMix);
            chkMix.Margin = new Padding(P(12), P(6), P(3), P(2));
            simpleDetailRow = detailRow;

            // ---- unten ----
            TableLayoutPanel bottom = new TableLayoutPanel();
            bottom.Dock = DockStyle.Fill;
            bottom.AutoSize = true;
            bottom.ColumnCount = 5;
            bottom.RowCount = 1;
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, P(200)));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.Margin = new Padding(0, P(6), 0, 0);
            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.AutoEllipsis = true;
            lblStatus.Text = "Bereit. Alles läuft lokal auf diesem PC - keine Datei verlässt ihn.";
            progress = new FluentProgress();
            progress.Dock = DockStyle.Fill;
            progress.Margin = new Padding(P(6), P(10), P(6), P(10));
            btnConvert = new FluentButton();
            btnConvert.Text = "In WMF umwandeln";
            btnConvert.AutoSize = true;
            btnConvert.Padding = new Padding(P(14), P(6), P(14), P(6));
            btnConvert.Font = new Font(Fluent.FontName(true), Font.Size + 1.5f);
            btnConvert.Padding = new Padding(P(22), P(8), P(22), P(8));
            StyleButton(btnConvert, true);
            btnConvert.Click += delegate { StartConvert(); };
            btnOpenFolder = new FluentButton();
            btnOpenFolder.Text = "Ordner öffnen";
            btnOpenFolder.AutoSize = true;
            btnOpenFolder.Padding = new Padding(P(12), P(8), P(12), P(8));
            StyleButton(btnOpenFolder, false);
            btnOpenFolder.Margin = new Padding(P(3), P(3), P(8), P(3));
            btnOpenFolder.Enabled = false;
            btnOpenFolder.Click += delegate { OpenOutputFolder(); };
            new ToolTip().SetToolTip(btnOpenFolder, "Zeigt die zuletzt gespeicherte WMF-Datei im Explorer.");
            LinkLabel lnkVersion = MakeChangelogLink("V" + Program.VersionText + " – Was ist neu?");
            lnkVersion.Anchor = AnchorStyles.Left;
            lnkVersion.Margin = new Padding(P(3), P(3), P(14), P(3));
            bottom.Controls.Add(lnkVersion, 0, 0);
            bottom.Controls.Add(lblStatus, 1, 0);
            bottom.Controls.Add(progress, 2, 0);
            bottom.Controls.Add(btnOpenFolder, 3, 0);
            bottom.Controls.Add(btnConvert, 4, 0);
            root.Controls.Add(bottom, 0, 3);
            // no AcceptButton: Enter in a number field must not start a conversion (it overwrites files)

            simpleCard = (Card)BuildSimpleArea();
            simpleCard.AutoSize = false;
            simpleCard.Dock = DockStyle.Bottom;
            Panel gap = new Panel(); gap.Dock = DockStyle.Bottom; gap.Height = P(10);
            split.Panel1.Controls.Add(gap);
            split.Panel1.Controls.Add(simpleCard);   // docked after the list: at the bottom of the left column
            split.Panel1.Resize += delegate { FitSettingsHeight(); };

            // keep the two size radios as one group even if they end up in different containers
            LinkRadios(rbDpiImage, rbWidthMm);

            foreach (RadioButton rb in new RadioButton[] { rbColor, rbGray, rbBw, rbDither, rbSpot, rbSpotDither, rbDpiImage, rbWidthMm, rbOutSame, rbOutFolder })
                rb.CheckedChanged += delegate { UpdateEnabled(); SchedulePreview(); };
            
            numWidthMm.ValueChanged += delegate { if (!loadingSettings) rbWidthMm.Checked = true; SchedulePreview(); };

            ResumeLayout(true);
            split.SplitterDistance = (int)(split.Width * splitFrac);
            split.SplitterMoved += delegate { if (split.Width > 0 && Visible) splitFrac = (double)split.SplitterDistance / split.Width; };
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                split.Panel1MinSize = P(460);
                FitSettingsHeight();
                split.Panel2MinSize = P(420);
                split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(split.Width - split.Panel2MinSize, (int)(split.Width * splitFrac)));
            }
            catch (Exception) { }
        }

        // ---------- einfache Ansicht ----------

        // The few settings everyone needs: what is printed (preset), foil color, size, available ribbons.
        Control BuildSimpleArea()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.AutoSize = true;
            t.Dock = DockStyle.Fill;
            t.ColumnCount = 2;
            t.RowCount = 0;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            cbPreset = new ComboBox();
            cbPreset.DropDownStyle = ComboBoxStyle.DropDownList;
            cbPreset.Items.AddRange(PresetNames);
            cbPreset.SelectedIndex = 0;
            cbPreset.Width = P(330);
            cbPreset.SelectedIndexChanged += delegate { OnPresetChanged(); };
            FlowLayoutPanel r1 = NewRow();
            Label lblFolie = MakeLabel("Farbe der Folie:");
            lblFolie.Font = new Font(Font, FontStyle.Bold);
            lblFolie.Margin = new Padding(P(3), P(6), P(3), P(3));
            r1.Controls.AddRange(new Control[] { cbPreset, lblFolie, cbMaterial });
            AddSimpleRow(t, "Was wird gedruckt?", r1);

            FlowLayoutPanel r2 = NewRow();
            Label hh = MakeLabel("mm   (die Höhe passt sich an)");
            rbDpiImage.Margin = new Padding(P(12), P(3), P(3), P(2));
            chkAutoCrop = new CheckBox();
            chkAutoCrop.Text = "Weiße Ränder abschneiden";
            chkAutoCrop.AutoSize = true;
            chkAutoCrop.Checked = true;
            chkAutoCrop.Margin = new Padding(P(3), P(4), P(3), P(2));
            chkAutoCrop.CheckedChanged += delegate { SchedulePreview(); };
            new ToolTip().SetToolTip(chkAutoCrop, "Leere Ränder (weiß bzw. in der Farbe der Folie) werden abgeschnitten.\n" +
                "Die Breite gilt dann für das eigentliche Motiv.");
            r2.Controls.AddRange(new Control[] { rbWidthMm, numWidthMm, hh, rbDpiImage, chkAutoCrop });
            AddSimpleRow(t, "Größe:", r2);

            inkRow.WrapContents = false;
            AddSimpleRow(t, "Farbbänder:", inkRow);
            AddSimpleRow(t, "Feinheit:", simpleDetailRow);
            AddSimpleRow(t, "Speichern in:", saveRow);

            btnAdvanced = MakeButton("Erweiterte Einstellungen...", delegate { ShowAdvanced(); });
            btnAdvanced.Margin = new Padding(P(3), P(3), P(6), P(3));
            btnReset = MakeButton("Einstellungen zurücksetzen", delegate { ResetSettings(); });
            lblPresetHint = MakeLabel("Eigene Einstellungen aktiv");
            lblPresetHint.ForeColor = Color.FromArgb(170, 85, 0);
            lblPresetHint.Visible = false;
            FlowLayoutPanel r4 = NewRow();
            btnAddInk.Text = "Eigene Farbe hinzufügen...";
            btnAddInk.Margin = new Padding(P(3), P(3), P(6), P(3));
            r4.Controls.AddRange(new Control[] { btnAdvanced, btnAddInk, btnReset, lblPresetHint });
            AddSimpleRow(t, "", r4);

            Card g = Group("Einstellungen", t);
            g.Margin = new Padding(0, P(6), 0, 0);
            g.Badge = Logo;
            simpleTable = t;
            return g;
        }

        // the settings card is exactly as high as its (wrapped) rows need at the column's width
        void FitSettingsHeight()
        {
            if (simpleCard == null || simpleTable == null) return;
            int w = split.Panel1.ClientSize.Width - simpleCard.Padding.Horizontal - simpleCard.Margin.Horizontal;
            if (w <= 50) return;
            int h = simpleTable.GetPreferredSize(new Size(w, 0)).Height + simpleCard.Padding.Vertical;
            if (simpleCard.Height != h) simpleCard.Height = h;
        }

        void AddSimpleRow(TableLayoutPanel t, string label, Control content)
        {
            int r = t.RowCount++;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Label l = MakeLabel(label);
            l.Font = new Font(Font, FontStyle.Bold);
            l.Margin = new Padding(P(3), P(7), P(10), P(3));
            FlowLayoutPanel f = content as FlowLayoutPanel;
            if (f != null) { f.WrapContents = true; f.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top; }
            if (label.Length == 0)   // no label: the row uses the full width (buttons)
            {
                t.Controls.Add(content, 0, r);
                t.SetColumnSpan(content, 2);
                return;
            }
            t.Controls.Add(l, 0, r);
            t.Controls.Add(content, 1, r);
        }

        // Troll-IT company logo, embedded in the exe (src\logo.png); null if missing
        static Image logo;
        static bool logoLoaded;
        internal static Image Logo
        {
            get
            {
                if (!logoLoaded)
                {
                    logoLoaded = true;
                    try
                    {
                        using (Stream s = typeof(MainForm).Assembly.GetManifestResourceStream("WmfConverter.logo.png"))
                            if (s != null) using (Image img = Image.FromStream(s)) logo = new Bitmap(img);
                    }
                    catch (Exception) { logo = null; }
                }
                return logo;
            }
        }

        // ---------- Änderungsprotokoll ----------

        LinkLabel MakeChangelogLink(string text)
        {
            LinkLabel l = new LinkLabel();
            l.Text = text;
            l.AutoSize = true;
            l.LinkColor = Fluent.Accent;
            l.ActiveLinkColor = Fluent.Accent;
            l.LinkBehavior = LinkBehavior.HoverUnderline;
            l.LinkClicked += delegate { ShowChangelog(); };
            new ToolTip().SetToolTip(l, "Zeigt alle Versionen und was sich jeweils geändert hat.");
            return l;
        }

        // CHANGELOG.md is built into the exe (build.ps1), so the text always belongs to this version
        internal static string ChangelogText()
        {
            try
            {
                using (Stream s = typeof(MainForm).Assembly.GetManifestResourceStream("WmfConverter.CHANGELOG.md"))
                    if (s != null) using (StreamReader r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
            }
            catch (Exception) { }
            return null;
        }

        Form changelogForm;

        void ShowChangelog()
        {
            if (changelogForm != null && !changelogForm.IsDisposed) { changelogForm.Activate(); return; }
            string md = ChangelogText();
            if (md == null) { MessageBox.Show(this, "Das Änderungsprotokoll ist in dieser Version nicht enthalten.", Text); return; }
            Form f = new Form();
            f.HandleCreated += delegate { Fluent.StyleTitleBar(f); };
            f.Text = "Änderungsprotokoll - WMF-Konverter V" + Program.VersionText;
            f.Font = Font;
            f.BackColor = PageColor;
            f.ShowInTaskbar = false;
            f.MinimizeBox = false;
            f.StartPosition = FormStartPosition.CenterParent;
            f.Size = new Size(P(820), Math.Min(P(760), Screen.FromControl(this).WorkingArea.Height - P(40)));
            f.MinimumSize = new Size(P(420), P(300));
            f.Padding = new Padding(P(10));
            try { f.Icon = Icon; } catch (Exception) { }
            RichTextBox box = new RichTextBox();
            box.Dock = DockStyle.Fill;
            box.ReadOnly = true;
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Color.White;
            box.DetectUrls = false;
            box.ShortcutsEnabled = true;
            Panel card = new Panel();
            card.Dock = DockStyle.Fill;
            card.BackColor = Color.White;
            card.Padding = new Padding(P(14), P(10), P(6), P(10));
            card.Controls.Add(box);
            Button close = MakeButton("Schließen", delegate { f.Close(); });
            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Bottom;
            bar.FlowDirection = FlowDirection.RightToLeft;
            bar.AutoSize = true;
            bar.Padding = new Padding(0, P(8), 0, 0);
            bar.Controls.Add(close);
            f.Controls.Add(card);
            f.Controls.Add(bar);
            f.CancelButton = close;
            RenderMarkdown(box, md);
            box.SelectionStart = 0;
            box.ScrollToCaret();
            f.ActiveControl = close;
            changelogForm = f;
            f.Show(this);
        }

        // Small Markdown renderer for the changelog: headings, bullets (with wrapped lines), tables, **bold**, `code`.
        void RenderMarkdown(RichTextBox box, string md)
        {
            Font body = box.Font = new Font(Font.FontFamily, Font.Size + 0.5f);
            Font bold = new Font(body, FontStyle.Bold);
            Font h1 = new Font(Fluent.FontName(true), Font.Size + 7f, FontStyle.Bold);
            Font h2 = new Font(Fluent.FontName(true), Font.Size + 3f, FontStyle.Bold);
            int indent = P(18);

            // blocks: soft-wrapped lines are joined into their paragraph / bullet
            List<string[]> blocks = new List<string[]>();   // { kind, text }
            foreach (string raw in md.Replace("\r", "").Split('\n'))
            {
                string line = raw.TrimEnd();
                string t = line.Trim();
                if (t.Length == 0) { blocks.Add(new[] { "gap", "" }); continue; }
                if (t.StartsWith("## ")) { blocks.Add(new[] { "h2", t.Substring(3) }); continue; }
                if (t.StartsWith("# ")) { blocks.Add(new[] { "h1", t.Substring(2) }); continue; }
                if (t.StartsWith("|"))
                {
                    if (t.Replace("|", "").Replace("-", "").Replace(":", "").Trim().Length == 0) continue;   // |---|
                    string[] cells = t.Trim('|').Split('|');
                    for (int i = 0; i < cells.Length; i++) cells[i] = cells[i].Trim();
                    bool head = blocks.Count == 0 || blocks[blocks.Count - 1][0] != "row" && blocks[blocks.Count - 1][0] != "head";
                    blocks.Add(new[] { head ? "head" : "row", string.Join("   ·   ", cells) });
                    continue;
                }
                if (t.StartsWith("- ")) { blocks.Add(new[] { "li", t.Substring(2) }); continue; }
                string[] last = blocks.Count > 0 ? blocks[blocks.Count - 1] : null;
                if (last != null && (last[0] == "li" || last[0] == "p")) { last[1] += " " + t; continue; }
                blocks.Add(new[] { "p", t });
            }

            box.Clear();
            bool first = true;
            foreach (string[] b in blocks)
            {
                if (b[0] == "gap") continue;
                if (!first) box.AppendText("\n");
                int start = box.TextLength;
                box.SelectionStart = start;
                box.SelectionIndent = 0; box.SelectionHangingIndent = 0;
                switch (b[0])
                {
                    case "h1":
                        AppendStyled(box, b[1], h1, h1, Fluent.Text);
                        break;
                    case "h2":
                        box.SelectionFont = body; box.AppendText(first ? "" : "\n");
                        box.SelectionStart = box.TextLength;
                        AppendStyled(box, b[1], h2, h2, Fluent.Accent);
                        break;
                    case "li":
                        box.SelectionIndent = P(6); box.SelectionHangingIndent = indent;
                        box.SelectionFont = body; box.SelectionColor = Fluent.Text;
                        box.AppendText("•\t");
                        AppendStyled(box, b[1], body, bold, Fluent.Text);
                        break;
                    case "head":
                        box.SelectionIndent = P(6);
                        AppendStyled(box, b[1], bold, bold, Fluent.Text);
                        break;
                    case "row":
                        box.SelectionIndent = P(6);
                        AppendStyled(box, b[1], body, bold, Fluent.Text);
                        break;
                    default:
                        AppendStyled(box, b[1], body, bold, HintColor);
                        break;
                }
                if (b[0] == "li")
                {
                    box.Select(start, box.TextLength - start);
                    box.SelectionIndent = P(6); box.SelectionHangingIndent = indent;
                    box.SelectionTabs = new int[] { P(6) + indent };
                    box.Select(box.TextLength, 0);
                }
                first = false;
            }
        }

        // appends text with **bold** parts; `code` and [text](link) are shown as plain text
        static void AppendStyled(RichTextBox box, string text, Font normal, Font strong, Color color)
        {
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]*\)", "$1").Replace("`", "");
            string[] parts = text.Split(new[] { "**" }, StringSplitOptions.None);
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) continue;
                box.SelectionStart = box.TextLength;
                box.SelectionLength = 0;
                box.SelectionFont = i % 2 == 1 ? strong : normal;
                box.SelectionColor = color;
                box.AppendText(parts[i]);
            }
        }

        void BuildAdvancedWindow(Control content)
        {
            advForm = new Form();
            advForm.HandleCreated += delegate { Fluent.StyleTitleBar(advForm); };
            advForm.Text = "Erweiterte Einstellungen - WMF-Konverter";
            advForm.Font = Font;
            advForm.BackColor = PageColor;
            advForm.FormBorderStyle = FormBorderStyle.FixedDialog;
            advForm.MaximizeBox = false; advForm.MinimizeBox = false;
            advForm.ShowInTaskbar = false;
            advForm.StartPosition = FormStartPosition.Manual;
            advForm.AutoSize = true;
            advForm.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            advForm.Padding = new Padding(P(8));
            try { advForm.Icon = Icon; } catch (Exception) { }
            FlowLayoutPanel stack = NewStack();
            stack.Dock = DockStyle.None;
            Label intro = MakeLabel("Änderungen wirken sofort, die Vorschau im Hauptfenster zeigt das Ergebnis.");
            intro.ForeColor = HintColor;
            Button close = MakeButton("Schließen", delegate { advForm.Hide(); });
            close.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            // footer: company logo and version on the left, "Schließen" on the right
            TableLayoutPanel footer = new TableLayoutPanel();
            footer.AutoSize = true; footer.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            footer.ColumnCount = 3; footer.RowCount = 1;
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Margin = new Padding(0, P(6), 0, 0);
            footer.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            if (Logo != null)
            {
                PictureBox pb = new PictureBox();
                pb.Image = Logo;
                pb.SizeMode = PictureBoxSizeMode.Zoom;
                pb.Height = P(40);
                pb.Width = (int)Math.Round((double)Logo.Width * pb.Height / Logo.Height);
                pb.Margin = new Padding(P(3), P(3), P(10), P(3));
                pb.BackColor = Color.Transparent;
                footer.Controls.Add(pb, 0, 0);
            }
            Label made = MakeLabel("WMF-Konverter V" + Program.VersionText + "\nein Werkzeug von Troll-IT");
            made.ForeColor = HintColor;
            made.Margin = new Padding(P(3), P(3), P(3), 0);
            LinkLabel lnkLog = MakeChangelogLink("Änderungsprotokoll (alle Versionen) anzeigen");
            lnkLog.Margin = new Padding(P(3), P(2), P(3), P(3));
            FlowLayoutPanel madeStack = NewStack();
            madeStack.Dock = DockStyle.None;
            madeStack.Anchor = AnchorStyles.Left;
            madeStack.Controls.AddRange(new Control[] { made, lnkLog });
            footer.Controls.Add(madeStack, 1, 0);
            footer.Controls.Add(close, 2, 0);
            stack.Controls.AddRange(new Control[] { intro, content, footer });
            // the footer spans the window's width (the stack sizes itself to the widest row)
            advForm.Load += delegate { footer.MinimumSize = new Size(content.Width, 0); };
            advForm.Controls.Add(stack);
            advForm.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; advForm.Hide(); }
            };
        }

        void ShowAdvanced()
        {
            if (advForm.Owner == null) advForm.Owner = this;
            if (!advForm.Visible)
            {
                // above the lower part of the main window, inside the screen
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                Size sz = advForm.PreferredSize;
                int x = Math.Max(wa.Left, Math.Min(Left + (Width - sz.Width) / 2, wa.Right - sz.Width));
                int y = Math.Max(wa.Top, Math.Min(Bottom - sz.Height - P(90), wa.Bottom - sz.Height));
                advForm.Location = new Point(x, y);
                advForm.Show(this);
            }
            advForm.Activate();
        }

        void OnPresetChanged()
        {
            if (syncingPreset) return;
            int i = cbPreset.SelectedIndex;
            if (i == 2) { ShowAdvanced(); return; }   // "Eigene Einstellungen": show them
            ApplyPreset(i);
        }

        // 0 = scharfe Farbflächen, 1 = mit Abstufungen. Foil, ribbons and size are left as they are.
        void ApplyPreset(int i)
        {
            applyingPreset = true;
            try
            {
                if (i == 0) rbSpot.Checked = true;
                else { rbSpotDither.Checked = true; cbDither.SelectedIndex = 0; chkMix.Checked = true; }
                tbThreshold.Value = 128;
            }
            finally { applyingPreset = false; }
            UpdateEnabled();
            SyncPreset();
            SchedulePreview();
        }

        int CurrentPreset()
        {
            if (tbThreshold.Value != 128) return 2;     // detail and mixing are fine-tuning on the main tab
            if (rbSpot.Checked) return 0;
            if (rbSpotDither.Checked && cbDither.SelectedIndex == 0) return 1;
            return 2;
        }

        // Shows which preset the current settings match ("Eigene Einstellungen" if none).
        void SyncPreset()
        {
            if (cbPreset == null || applyingPreset) return;
            int p = CurrentPreset();
            if (cbPreset.SelectedIndex != p)
            {
                syncingPreset = true;
                cbPreset.SelectedIndex = p;
                syncingPreset = false;
            }
            lblPresetHint.Visible = p == 2;
        }

        static bool DefaultInk(Ink ink)
        {
            return Array.IndexOf(Ink.All, ink) >= 0 && ink.Name != "orange";
        }

        // Back to the first-start settings. Only the controls are reset; the settings file is just rewritten.
        void ResetSettings()
        {
            if (MessageBox.Show(this, "Alle Einstellungen auf die Grundeinstellung zurücksetzen?\n\n" +
                "Danach: scharfe Farbflächen, weiße Folie, Breite 50 mm,\nFarbbänder Schwarz, Weiß, Rot, Gelb, Blau, Grün.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            loadingSettings = true;
            try
            {
                vectorBeforeSpot = null;
                chkVector.Checked = false;
                rbSpot.Checked = true;
                tbThreshold.Value = 128;
                tbDetail.Value = 3;
                cbDither.SelectedIndex = 0;
                chkInvert.Checked = false;
                numColors.Value = 8;
                cbMaterial.SelectedIndex = 0;   // Weiß
                foreach (CheckBox cb in inkChecks) cb.Checked = DefaultInk((Ink)cb.Tag);
                chkSeparate.Checked = false;
                chkMix.Checked = true;
                numPrinterDpi.Value = 300;
                numWidthMm.Value = 50;
                rbWidthMm.Checked = true;
                rbOutSame.Checked = true;
                cbPpt.SelectedIndex = 0;
            }
            finally { loadingSettings = false; }
            UpdateEnabled();
            SyncPreset();
            SaveSettings();
            SchedulePreview();
            lblStatus.Text = "Einstellungen zurückgesetzt.";
        }

        void OpenOutputFolder()
        {
            if (lastOutput == null) return;
            try
            {
                if (File.Exists(lastOutput))
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + lastOutput + "\"");
                else
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(lastOutput) + "\"");
            }
            catch (Exception ex) { MessageBox.Show(this, "Ordner kann nicht geöffnet werden:\n" + ex.Message, Text); }
        }

        // Big list of the ribbons the previewed print needs, with color swatches.
        void SetNeeded(List<int> rgbs, List<string> labels, int material)
        {
            needRow.SuspendLayout();
            while (needRow.Controls.Count > 0)
            {
                Control c = needRow.Controls[0];
                needRow.Controls.RemoveAt(0);
                foreach (Control cc in c.Controls) { PictureBox pi = cc as PictureBox; if (pi != null && pi.Image != null) pi.Image.Dispose(); }
                PictureBox p0 = c as PictureBox;
                if (p0 != null && p0.Image != null) p0.Image.Dispose();
                c.Dispose();
            }
            if (labels != null)
            {
                Font big = new Font(Font.FontFamily, Font.Size + 1.5f, FontStyle.Bold);
                Label head = new Label();
                head.AutoSize = true;
                head.Font = big;
                head.Margin = new Padding(P(3), P(3), P(10), P(3));
                head.Text = labels.Count == 0 ? "Nichts zu drucken (alles hat die Farbe der Folie)." : "Für diesen Druck brauchen Sie:";
                needRow.Controls.Add(head);
                bool white = false;
                for (int i = 0; i < labels.Count; i++)
                {
                    PictureBox sw = new PictureBox();
                    sw.Image = Swatch(rgbs[i], P(20));
                    sw.SizeMode = PictureBoxSizeMode.AutoSize;
                    sw.Margin = new Padding(P(6), P(4), P(4), P(2));
                    Label l = new Label();
                    l.AutoSize = true;
                    l.Font = big;
                    l.Text = labels[i];
                    l.Margin = new Padding(0, P(3), P(10), P(2));
                    // swatch and name stay together when the row wraps
                    FlowLayoutPanel pair = new FlowLayoutPanel();
                    pair.AutoSize = true; pair.WrapContents = false; pair.Margin = new Padding(0);
                    pair.Controls.Add(sw); pair.Controls.Add(l);
                    needRow.Controls.Add(pair);
                    if (rgbs[i] == 0xFFFFFF) white = true;
                }
                if (white && material != 0xFFFFFF)
                {
                    Label w = new Label();
                    w.AutoSize = true;
                    w.ForeColor = Color.FromArgb(170, 85, 0);
                    w.Margin = new Padding(P(3), P(5), P(3), P(3));
                    w.Text = "Hinweis: Weiße Flächen der Vorlage werden mit dem weißen Farbband gedruckt.";
                    needRow.Controls.Add(w);
                }
            }
            needRow.ResumeLayout(true);
        }

        // Makes radio buttons in different containers behave as one group (selecting one clears the others).
        static void LinkRadios(params RadioButton[] group)
        {
            foreach (RadioButton rb in group)
            {
                RadioButton self = rb;
                self.CheckedChanged += delegate
                {
                    if (!self.Checked) return;
                    foreach (RadioButton other in group) if (other != self && other.Checked) other.Checked = false;
                };
            }
        }

        // ---------- Druckfarben ----------

        CheckBox AddInkCheck(Ink ink, bool chk)
        {
            CheckBox cb = new CheckBox();
            cb.Text = ink.Label;
            cb.Tag = ink;
            cb.AutoSize = true;
            cb.Checked = chk;
            cb.Margin = new Padding(P(3), P(1), P(3), P(1));
            cb.Image = Swatch(ink.Look);   // how the real ribbon looks (e.g. teal green)
            cb.ImageAlign = ContentAlignment.MiddleLeft;
            cb.TextImageRelation = TextImageRelation.ImageBeforeText;
            cb.CheckedChanged += delegate { SchedulePreview(); };
            inkChecks.Add(cb);
            int at = btnAddInk != null && inkRow.Controls.Contains(btnAddInk) ? inkRow.Controls.GetChildIndex(btnAddInk) : -1;
            inkRow.Controls.Add(cb);
            if (at >= 0) inkRow.Controls.SetChildIndex(cb, at);
            return cb;
        }

        Bitmap Swatch(int rgb) { return Swatch(rgb, P(14)); }

        Bitmap Swatch(int rgb, int s)
        {
            Bitmap b = new Bitmap(s, s);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.Clear(Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255));
                g.DrawRectangle(Pens.Gray, 0, 0, s - 1, s - 1);
            }
            return b;
        }

        // ---------- echte Farbbandfarben ----------

        static readonly Dictionary<string, int> defaultLooks = CaptureDefaultLooks();
        static Dictionary<string, int> CaptureDefaultLooks()
        {
            Dictionary<string, int> d = new Dictionary<string, int>();
            foreach (Ink ink in Ink.All) d[ink.Name] = ink.Look;
            return d;
        }
        static int DefaultLook(Ink ink) { int v; return defaultLooks.TryGetValue(ink.Name, out v) ? v : ink.Rgb; }


        void RefreshInkSwatches()
        {
            foreach (CheckBox cb in inkChecks)
            {
                Image old = cb.Image;
                cb.Image = Swatch(((Ink)cb.Tag).Look);
                if (old != null) old.Dispose();
            }
        }

        // Window to set how the ribbons really look. Colors are matched by these values and the preview shows
        // them; the WMF keeps the pure colors Lighthouse separates by.
        void ShowRibbonColors()
        {
            using (Form d = new Form())
            {
                d.Text = "Echte Farbbandfarben - WMF-Konverter";
                d.Font = Font; d.ForeColor = Fluent.Text; d.BackColor = PageColor;
                d.FormBorderStyle = FormBorderStyle.FixedDialog;
                d.MaximizeBox = false; d.MinimizeBox = false; d.ShowInTaskbar = false;
                d.StartPosition = FormStartPosition.CenterParent;
                d.AutoSize = true; d.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                d.Padding = new Padding(P(10));
                try { d.Icon = Icon; } catch (Exception) { }
                d.HandleCreated += delegate { Fluent.StyleTitleBar(d); };

                FlowLayoutPanel stack = NewStack();
                stack.Dock = DockStyle.None;
                Label intro = MakeLabel("So sehen Ihre Farbbänder wirklich aus. Danach ordnet das Programm die Farben des Bildes zu,\n" +
                    "und die Vorschau zeigt diese Farben. In der WMF stehen weiterhin die reinen Farben, die Lighthouse trennt.\n" +
                    "Zum Ändern auf ein Farbfeld klicken.");
                intro.ForeColor = HintColor;

                TableLayoutPanel t = new TableLayoutPanel();
                t.AutoSize = true; t.ColumnCount = 4; t.RowCount = 0;
                t.Dock = DockStyle.Fill;   // inside the card, below its title
                List<Action> refreshers = new List<Action>();
                foreach (Ink ink0 in Ink.All)
                {
                    Ink ink = ink0;
                    if (!Chromatic(ink.Rgb)) continue;   // black and white look like themselves
                    int r = t.RowCount++;
                    t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    PictureBox sw = new PictureBox();
                    sw.SizeMode = PictureBoxSizeMode.AutoSize;
                    sw.Cursor = Cursors.Hand;
                    sw.Margin = new Padding(P(3), P(4), P(10), P(4));
                    Label name = MakeLabel(ink.Label);
                    name.Font = new Font(Font, FontStyle.Bold);
                    name.MinimumSize = new Size(P(80), 0);
                    Label val = MakeLabel("");
                    val.ForeColor = HintColor;
                    val.MinimumSize = new Size(P(300), 0);
                    Button std = MakeButton("Standard", null);
                    Action refresh = delegate
                    {
                        Image old = sw.Image;
                        sw.Image = Swatch(ink.Look, P(26));
                        if (old != null) old.Dispose();
                        val.Text = "#" + ink.Look.ToString("X6") + (ink.Look == ink.Rgb ? "   (reine Farbe)" : "   (in der WMF: #" + ink.Rgb.ToString("X6") + ")");
                        std.Enabled = ink.Look != DefaultLook(ink);
                    };
                    refreshers.Add(refresh);
                    EventHandler pick = delegate
                    {
                        int? c = PickColor(ink.Look);
                        if (c == null) return;
                        ink.Look = c.Value; refresh(); LooksChanged();
                    };
                    sw.Click += pick;
                    std.Click += delegate { ink.Look = DefaultLook(ink); refresh(); LooksChanged(); };
                    refresh();
                    t.Controls.Add(sw, 0, r); t.Controls.Add(name, 1, r); t.Controls.Add(val, 2, r); t.Controls.Add(std, 3, r);
                }
                Card card = Group("Farbbänder", t);
                card.Dock = DockStyle.None;

                FlowLayoutPanel buttons = NewRow();
                Button sheet = MakeButton("Lighthouse-Bestellliste (Standard)", delegate
                {
                    foreach (Ink ink in Ink.All) ink.Look = DefaultLook(ink);
                    foreach (Action a in refreshers) a();
                    LooksChanged();
                });
                new ToolTip().SetToolTip(sheet, "Farben aus den Farbfeldern der Lighthouse-Bestellliste (CPM-200 Farbbänder)");
                Button iso = MakeButton("Sicherheitsfarben ISO 3864 / RAL", delegate
                {
                    Ink.UseSafetyLooks();
                    foreach (Action a in refreshers) a();
                    LooksChanged();
                });
                new ToolTip().SetToolTip(iso, "Rot = RAL 3001, Gelb = RAL 1003, Blau = RAL 5005, Grün = RAL 6032 (Notausgang-Grün)");
                Button pure = MakeButton("Reine Bildschirmfarben", delegate
                {
                    Ink.UsePureLooks();
                    foreach (Action a in refreshers) a();
                    LooksChanged();
                });
                Button close = MakeButton("Schließen", delegate { d.Close(); });
                StyleButton(close, true);
                close.Margin = new Padding(P(24), P(3), P(3), P(3));
                buttons.Controls.AddRange(new Control[] { sheet, iso, pure, close });
                stack.Controls.AddRange(new Control[] { intro, card, buttons });
                d.Controls.Add(stack);
                d.ShowDialog(this);
            }
        }

        void LooksChanged()
        {
            RefreshInkSwatches();
            SaveSettings();
            SchedulePreview();
        }

        static bool Chromatic(int rgb)
        {
            int r = (rgb >> 16) & 255, g = (rgb >> 8) & 255, b = rgb & 255;
            return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) >= 40;
        }

        int? PickColor(int initial)
        {
            using (ColorDialog d = new ColorDialog())
            {
                d.FullOpen = true;
                d.Color = Color.FromArgb((initial >> 16) & 255, (initial >> 8) & 255, initial & 255);
                if (d.ShowDialog(this) != DialogResult.OK) return null;
                return (d.Color.R << 16) | (d.Color.G << 8) | d.Color.B;
            }
        }

        void AddCustomInk()
        {
            int? c = PickColor(0x808080);
            if (c == null) return;
            foreach (CheckBox cb in inkChecks)
                if (((Ink)cb.Tag).Rgb == c.Value) { cb.Checked = true; return; }
            AddInkCheck(Ink.Custom(c.Value), true);
            SchedulePreview();
        }

        object lastMaterialItem;

        void OnMaterialChanged()
        {
            if (cbMaterial.SelectedItem is string)   // "Andere Farbe..."
            {
                int? c = PickColor(0x808080);
                if (c == null) { cbMaterial.SelectedItem = lastMaterialItem ?? cbMaterial.Items[0]; return; }
                Ink custom = Ink.Custom(c.Value);
                cbMaterial.Items.Insert(cbMaterial.Items.Count - 1, custom);
                cbMaterial.SelectedItem = custom;
                return;
            }
            lastMaterialItem = cbMaterial.SelectedItem;
            if (!loadingSettings && !rbSpot.Checked && !rbSpotDither.Checked) rbSpot.Checked = true;
            UpdateEnabled();
            SchedulePreview();
        }

        int MaterialRgb()
        {
            Ink m = cbMaterial.SelectedItem as Ink;
            return m != null ? m.Rgb : 0xFFFFFF;
        }

        // ---------- kleine Helfer ----------

        Button MakeButton(string text, EventHandler click)
        {
            Button b = new FluentButton();
            b.Text = text;
            b.AutoSize = true;
            b.Padding = new Padding(P(8), P(3), P(8), P(3));
            b.Click += click;
            StyleButton(b, false);
            return b;
        }

        // compact button for the preview toolbar (normal buttons are at least ~75 px wide)
        Button MakeToolButton(string text, EventHandler click)
        {
            Button b = MakeButton(text, click);
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(P(6), P(1), P(6), P(1));
            b.Margin = new Padding(P(2), P(2), P(2), P(2));
            return b;
        }

        RadioButton MakeRadio(string text, bool chk)
        {
            RadioButton r = new RadioButton();
            r.Text = text;
            r.AutoSize = true;
            r.Checked = chk;
            r.Margin = new Padding(P(3), P(3), P(3), P(2));
            return r;
        }

        Label MakeLabel(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Margin = new Padding(P(3), P(6), P(3), P(3));
            return l;
        }

        NumericUpDown MakeNumber(decimal min, decimal max, decimal val, int decimals)
        {
            NumericUpDown n = new NumericUpDown();
            n.Minimum = min; n.Maximum = max; n.DecimalPlaces = decimals; n.Value = val;
            n.Increment = decimals > 0 ? 0.5m : 1m;
            n.Width = P(75);
            return n;
        }

        FlowLayoutPanel NewStack()
        {
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.FlowDirection = FlowDirection.TopDown;
            f.WrapContents = false;
            f.AutoSize = true;
            f.Dock = DockStyle.Fill;
            return f;
        }

        FlowLayoutPanel NewRow()
        {
            FlowLayoutPanel f = new FlowLayoutPanel();
            f.FlowDirection = FlowDirection.LeftToRight;
            f.WrapContents = false;
            f.AutoSize = true;
            f.Margin = new Padding(0);
            return f;
        }

        Card Group(string title, Control content)
        {
            Card g = new Card(title, TitleFont(), P(12), P(30));
            g.Dock = DockStyle.Fill;
            g.AutoSize = true;
            g.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            g.Margin = new Padding(P(4));
            g.Controls.Add(content);
            return g;
        }

        Font TitleFont() { return new Font(Fluent.FontName(true), Font.Size + 2f); }

        // Flat, modern buttons. primary = the blue main action.
        void StyleButton(Button b, bool primary)
        {
            FluentButton fb = b as FluentButton;
            if (fb != null) fb.Primary = primary;
        }

        // ---------- Zustand ----------

        ConvertOptions GetOptions()
        {
            ConvertOptions o = new ConvertOptions();
            o.Mode = rbGray.Checked ? ColorMode.Grayscale
                   : rbBw.Checked ? ColorMode.BlackWhite
                   : rbDither.Checked ? ColorMode.Dithered
                   : rbSpot.Checked ? ColorMode.Spot
                   : rbSpotDither.Checked ? ColorMode.SpotDither
                   : ColorMode.Color;
            o.Threshold = tbThreshold.Value;
            o.Invert = chkInvert.Checked;
            o.Vector = chkVector.Checked || rbSpot.Checked;
            o.Colors = (int)numColors.Value;
            o.Material = MaterialRgb();
            o.Inks = new List<Ink>();
            foreach (CheckBox cb in inkChecks) if (cb.Checked) o.Inks.Add((Ink)cb.Tag);
            o.Separate = chkSeparate.Checked;
            o.MixInks = chkMix.Checked;
            o.PrinterDpi = (double)numPrinterDpi.Value;
            o.Dither = DitherValues[Math.Max(0, cbDither.SelectedIndex)];
            o.Detail = tbDetail.Value;
            o.AutoCrop = chkAutoCrop.Checked;
            
            if (rbWidthMm.Checked) o.WidthMm = (double)numWidthMm.Value;
            return o;
        }

        void UpdateEnabled()
        {
            bool idle = !converting;
            bool spot = rbSpot.Checked;
            // Printer colors are always vector: show the tick while in that mode, restore the user's choice after.
            if (spot && vectorBeforeSpot == null) { vectorBeforeSpot = chkVector.Checked; chkVector.Checked = true; }
            else if (!spot && vectorBeforeSpot != null) { bool v0 = vectorBeforeSpot.Value; vectorBeforeSpot = null; chkVector.Checked = v0; }
            bool spotDither = rbSpotDither.Checked;
            bool ribbons = spot || spotDither;
            bool vector = chkVector.Checked || spot;
            tbThreshold.Enabled = (rbBw.Checked || rbDither.Checked || ribbons) && idle;
            lblThresholdVal.Enabled = tbThreshold.Enabled;
            chkInvert.Enabled = !ribbons;
            chkVector.Enabled = !ribbons;
            rbDither.Enabled = !chkVector.Checked || spot;
            numColors.Enabled = lblColors.Enabled = vector && (rbColor.Checked || rbGray.Checked);
            cbMaterial.Enabled = ribbons;
            foreach (CheckBox cb in inkChecks) cb.Enabled = ribbons && !Ink.SameAsMaterial((Ink)cb.Tag, MaterialRgb());
            btnAddInk.Enabled = ribbons;
            chkSeparate.Enabled = ribbons;
            chkMix.Enabled = spotDither;
            if (btnOpenFolder != null) btnOpenFolder.Enabled = idle && lastOutput != null;
            if (btnReset != null) btnReset.Enabled = idle;
            if (cbPreset != null) cbPreset.Enabled = idle;
            numPrinterDpi.Enabled = rbDither.Checked || spotDither;
            cbDither.Enabled = lblDither.Enabled = rbDither.Checked || spotDither;
            bool detailUsed = rbDither.Checked || spotDither || vector;
            tbDetail.Enabled = lblDetail.Enabled = lblDetailCoarse.Enabled = lblDetailFine.Enabled = detailUsed && idle;
            txtOut.Enabled = idle;
            btnBrowseOut.Enabled = idle;
            btnAddFiles.Enabled = btnAddFolder.Enabled = btnRemove.Enabled = btnClear.Enabled = cbPpt.Enabled = idle;
            btnConvert.Enabled = idle && pptBusy == 0 && list.Items.Count > 0;
            if (!idle && mode != ToolMode.None) { mode = ToolMode.None; SchedulePreview(); }
            UpdateTools();
        }

        // ---------- Einstellungen merken ----------

        void SaveSettings()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                ConvertOptions o = GetOptions();
                sb.AppendLine("mode=" + o.Mode);
                sb.AppendLine("threshold=" + o.Threshold);
                sb.AppendLine("invert=" + o.Invert);
                sb.AppendLine("vector=" + (vectorBeforeSpot ?? chkVector.Checked));
                sb.AppendLine("colors=" + o.Colors);
                sb.AppendLine("material=" + o.Material.ToString("X6"));
                List<string> inks = new List<string>();
                foreach (CheckBox cb in inkChecks) inks.Add((cb.Checked ? "+" : "-") + ((Ink)cb.Tag).Rgb.ToString("X6"));
                sb.AppendLine("inks=" + string.Join(",", inks.ToArray()));
                sb.AppendLine("separate=" + o.Separate);
                sb.AppendLine("mix=" + o.MixInks);
                sb.AppendLine("printerdpi=" + o.PrinterDpi.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sb.AppendLine("dither=" + o.Dither);
                sb.AppendLine("detail=" + o.Detail);
                sb.AppendLine("size=" + (rbWidthMm.Checked ? "mm" : "image"));
                
                sb.AppendLine("mm=" + numWidthMm.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sb.AppendLine("out=" + (rbOutFolder.Checked ? "folder" : "same"));
                sb.AppendLine("outdir=" + txtOut.Text);
                sb.AppendLine("powerpoint=" + (cbPpt.SelectedIndex == 1 ? "objects" : "slide"));
                sb.AppendLine("officevector=" + chkOfficeVector.Checked);
                sb.AppendLine("autocrop=" + chkAutoCrop.Checked);
                Rectangle wb = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                sb.AppendLine(string.Format("fenster={0},{1},{2},{3},{4}", wb.X, wb.Y, wb.Width, wb.Height, WindowState == FormWindowState.Maximized));
                sb.AppendLine("teilung=" + splitFrac.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
                if (popForm != null) { popMax = popForm.WindowState == FormWindowState.Maximized; popBounds = popForm.WindowState == FormWindowState.Normal ? popForm.Bounds : popForm.RestoreBounds; }
                if (!popBounds.IsEmpty) sb.AppendLine(string.Format("grossansicht={0},{1},{2},{3},{4}", popBounds.X, popBounds.Y, popBounds.Width, popBounds.Height, popMax));
                List<string> looks = new List<string>();
                foreach (Ink ink in Ink.All) if (ink.Look != DefaultLook(ink)) looks.Add(ink.Name + ":" + ink.Look.ToString("X6"));
                sb.AppendLine("looks=" + string.Join(",", looks.ToArray()));
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile));
                File.WriteAllText(SettingsFile, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception) { }
        }

        // "x,y,w,h,max" -> bounds, only if they are on one of the screens (a monitor may have been removed)
        static Rectangle ParseBounds(Dictionary<string, string> s, string key, out bool max)
        {
            max = false;
            string v;
            if (!s.TryGetValue(key, out v)) return Rectangle.Empty;
            string[] p = v.Split(',');
            int x, y, w, h;
            if (p.Length < 4 || !int.TryParse(p[0], out x) || !int.TryParse(p[1], out y) || !int.TryParse(p[2], out w) || !int.TryParse(p[3], out h)) return Rectangle.Empty;
            max = p.Length > 4 && p[4] == "True";
            Rectangle r = new Rectangle(x, y, w, h);
            if (w < 300 || h < 200) return Rectangle.Empty;
            foreach (Screen sc in Screen.AllScreens)
            {
                Rectangle i = Rectangle.Intersect(sc.WorkingArea, r);
                if (i.Width >= 200 && i.Height >= 120) return r;
            }
            return Rectangle.Empty;
        }

        void LoadSettings()
        {
            if (!File.Exists(SettingsFile)) return;
            loadingSettings = true;
            try
            {
                Dictionary<string, string> s = new Dictionary<string, string>();
                foreach (string line in File.ReadAllLines(SettingsFile, Encoding.UTF8))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) s[line.Substring(0, i)] = line.Substring(i + 1);
                }
                string v;
                System.Globalization.CultureInfo inv = System.Globalization.CultureInfo.InvariantCulture;
                if (s.TryGetValue("vector", out v)) chkVector.Checked = v == "True";   // before mode (spot remembers it)
                if (s.TryGetValue("mode", out v))
                {
                    if (v == "Grayscale") rbGray.Checked = true;
                    else if (v == "BlackWhite") rbBw.Checked = true;
                    else if (v == "Dithered") rbDither.Checked = true;
                    else if (v == "Spot") rbSpot.Checked = true;
                    else if (v == "SpotDither") rbSpotDither.Checked = true;
                    else rbColor.Checked = true;
                }
                if (s.TryGetValue("threshold", out v)) tbThreshold.Value = Math.Max(1, Math.Min(254, int.Parse(v)));
                if (s.TryGetValue("invert", out v)) chkInvert.Checked = v == "True";
                if (s.TryGetValue("colors", out v)) numColors.Value = Math.Max(2, Math.Min(16, int.Parse(v)));
                if (s.TryGetValue("inks", out v))
                {
                    foreach (string item in v.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (item.Length < 7) continue;
                        bool on = item[0] == '+';
                        int rgb = int.Parse(item.Substring(1), System.Globalization.NumberStyles.HexNumber);
                        CheckBox found = null;
                        foreach (CheckBox cb in inkChecks) if (((Ink)cb.Tag).Rgb == rgb) found = cb;
                        if (found == null) { if (!on) continue; found = AddInkCheck(Ink.Custom(rgb), on); }   // old unchecked extras (e.g. ocker) are dropped
                        found.Checked = on;
                    }
                }
                if (s.TryGetValue("material", out v))
                {
                    int rgb = int.Parse(v, System.Globalization.NumberStyles.HexNumber);
                    if (rgb == 0xD4961E) rgb = Ink.FindFoil("ocker").Rgb;   // older versions: Ocker as a guessed color
                    object sel = null;
                    foreach (object it in cbMaterial.Items) { Ink ink = it as Ink; if (ink != null && ink.Rgb == rgb) { sel = it; break; } }
                    if (sel == null) { sel = Ink.Custom(rgb); cbMaterial.Items.Insert(cbMaterial.Items.Count - 1, sel); }
                    cbMaterial.SelectedItem = sel;
                }
                if (s.TryGetValue("separate", out v)) chkSeparate.Checked = v == "True";
                if (s.TryGetValue("mix", out v)) chkMix.Checked = v == "True";
                if (s.TryGetValue("dither", out v))
                    for (int di = 0; di < DitherValues.Length; di++) if (DitherValues[di].ToString() == v) cbDither.SelectedIndex = di;
                if (s.TryGetValue("detail", out v)) tbDetail.Value = Math.Max(1, Math.Min(5, int.Parse(v)));
                if (s.TryGetValue("printerdpi", out v)) numPrinterDpi.Value = Math.Max(numPrinterDpi.Minimum, Math.Min(numPrinterDpi.Maximum, decimal.Parse(v, inv)));
                
                if (s.TryGetValue("mm", out v)) numWidthMm.Value = Math.Max(numWidthMm.Minimum, Math.Min(numWidthMm.Maximum, decimal.Parse(v, inv)));
                if (s.TryGetValue("size", out v))
                {
                    if (v == "mm") rbWidthMm.Checked = true;
                    else rbDpiImage.Checked = true;
                }
                if (s.TryGetValue("outdir", out v)) txtOut.Text = v;
                if (s.TryGetValue("powerpoint", out v)) cbPpt.SelectedIndex = v == "objects" ? 1 : 0;
                if (s.TryGetValue("officevector", out v)) chkOfficeVector.Checked = v != "False";
                if (s.TryGetValue("autocrop", out v)) chkAutoCrop.Checked = v != "False";
                bool wmax;
                Rectangle wr = ParseBounds(s, "fenster", out wmax);
                if (!wr.IsEmpty)
                {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = wr;
                    if (wmax) WindowState = FormWindowState.Maximized;
                }
                if (s.TryGetValue("teilung", out v))
                {
                    double t;
                    if (double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out t) && t > 0.15 && t < 0.7) splitFrac = t;
                }
                popBounds = ParseBounds(s, "grossansicht", out popMax);
                if (s.TryGetValue("looks", out v))
                    foreach (string item in v.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        int c = item.IndexOf(':'); int rgb;
                        Ink ink = c > 0 ? Ink.Find(item.Substring(0, c)) : null;
                        if (ink != null && Array.IndexOf(Ink.All, ink) >= 0 &&
                            int.TryParse(item.Substring(c + 1), System.Globalization.NumberStyles.HexNumber, null, out rgb)) ink.Look = rgb;
                    }
                RefreshInkSwatches();
                if (s.TryGetValue("out", out v)) { if (v == "folder") rbOutFolder.Checked = true; else rbOutSame.Checked = true; }
            }
            catch (Exception) { }
            finally { loadingSettings = false; }
        }

        // ---------- Dateiliste ----------

        void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = (!converting && e.Data.GetDataPresent(DataFormats.FileDrop)) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            if (converting) return;
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths != null) AddPaths(paths);
        }

        void AddFilesDialog()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Multiselect = true;
                d.Title = "Bilder, Vektorgrafiken (SVG, WMF, EMF), PowerPoint-, Word- oder PDF-Dateien wählen";
                d.Filter = "Alle unterstützten Dateien|*" + string.Join(";*", Converter.Extensions) + ";*.pptx;*.ppt;*.docx;*.doc;*.docm;*.pdf" +
                    "|Vektorgrafiken (SVG, WMF, EMF)|*.svg;*.wmf;*.emf|Alle Dateien|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) AddPaths(d.FileNames);
            }
        }

        void AddFolderDialog()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Alle Bilder in diesem Ordner hinzufügen (mit Unterordnern)";
                if (d.ShowDialog(this) == DialogResult.OK) AddPaths(new string[] { d.SelectedPath });
            }
        }

        void AddJobs(IEnumerable<Job> jobs)
        {
            list.BeginUpdate();
            foreach (Job j in jobs)
            {
                ListViewItem it = new ListViewItem(j.Display);
                it.SubItems.Add("");
                it.SubItems.Add(j.OutFolder);
                it.Tag = j;
                list.Items.Add(it);
            }
            list.EndUpdate();
            if (list.SelectedItems.Count == 0 && list.Items.Count > 0) list.Items[0].Selected = true;
        }

        void AddPaths(IEnumerable<string> paths)
        {
            int added = 0, skipped = 0;
            List<string> all = new List<string>(paths);
            foreach (string p in all)
                if (File.Exists(p) && !Converter.IsSupported(p) && !PowerPointImport.IsPowerPoint(p) && !PdfImport.IsPdf(p) && !WordImport.IsWord(p)) skipped++;

            List<Job> images = new List<Job>();
            List<string> ppts = new List<string>();
            foreach (string f in Converter.ExpandInputs(all))
            {
                if (!listed.Add(f)) continue;
                if (PowerPointImport.IsPowerPoint(f) || PdfImport.IsPdf(f) || WordImport.IsWord(f)) ppts.Add(f);
                else { images.Add(Converter.JobFor(f)); added++; }
            }
            AddJobs(images);
            lblStatus.Text = added + " Datei(en) hinzugefügt." + (skipped > 0 ? "  " + skipped + " Datei(en) übersprungen (kein unterstütztes Format)." : "");
            foreach (string ppt in ppts) StartPowerPointImport(ppt);
            UpdateEnabled();
            SchedulePreview();
        }

        void StartPowerPointImport(string ppt)
        {
            pptBusy++;
            UpdateEnabled();
            bool isPdf = PdfImport.IsPdf(ppt), isWord = WordImport.IsWord(ppt);
            lblStatus.Text = "Lese " + Path.GetFileName(ppt) + (isPdf ? " ..." : isWord ? " mit Word ..." : " mit PowerPoint ...");
            bool perObject = cbPpt.SelectedIndex == 1, vector = chkOfficeVector.Checked;
            Thread t = new Thread(delegate()
            {
                List<Job> jobs = null; string error = null;
                try
                {
                    Action<string> st = delegate(string msg) { UiAsync(delegate { lblStatus.Text = msg; }); };
                    jobs = isPdf ? PdfImport.Extract(ppt, tempRoot, st)
                         : isWord ? WordImport.Extract(ppt, tempRoot, st)
                         : PowerPointImport.Extract(ppt, tempRoot, perObject, vector, st);
                }
                catch (Exception ex) { error = ex.Message; }
                UiAsync(delegate
                {
                    pptBusy--;
                    if (error != null)
                    {
                        listed.Remove(ppt);
                        lblStatus.Text = Path.GetFileName(ppt) + ": " + error;
                        MessageBox.Show(this, Path.GetFileName(ppt) + ":\n" + error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else
                    {
                        AddJobs(jobs);
                        lblStatus.Text = Path.GetFileName(ppt) + ": " + jobs.Count + (isPdf || isWord ? " Seite(n)" : perObject ? " Objekt(e)" : " Folie(n)") + " übernommen. Nicht benötigte Einträge mit Entfernen löschen.";
                    }
                    UpdateEnabled();
                    SchedulePreview();
                });
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        void RemoveSelected()
        {
            if (converting) return;
            foreach (ListViewItem it in new List<ListViewItem>(EnumSelected())) list.Items.Remove(it);
            RebuildListed();
            UpdateEnabled();
            SchedulePreview();
        }

        void RebuildListed()
        {
            listed.Clear();
            foreach (ListViewItem it in list.Items) listed.Add(((Job)it.Tag).Source);
        }

        IEnumerable<ListViewItem> EnumSelected() { foreach (ListViewItem it in list.SelectedItems) yield return it; }

        void ClearList()
        {
            if (converting) return;
            list.Items.Clear();
            listed.Clear();
            UpdateEnabled();
            SchedulePreview();
        }

        void BrowseOut()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "WMF-Dateien in diesem Ordner speichern";
                if (Directory.Exists(txtOut.Text)) d.SelectedPath = txtOut.Text;
                if (d.ShowDialog(this) == DialogResult.OK) { txtOut.Text = d.SelectedPath; rbOutFolder.Checked = true; }
            }
        }

        // ---------- Vorschau ----------

        void SchedulePreview()
        {
            if (previewTimer == null || loadingSettings) return;
            SyncPreset();
            previewTimer.Stop();
            previewTimer.Start();
        }

        Job PreviewJob()
        {
            if (list.SelectedItems.Count > 0) return (Job)list.SelectedItems[0].Tag;
            if (list.Items.Count > 0) return (Job)list.Items[0].Tag;
            return null;
        }

        void StartPreview()
        {
            Job job = PreviewJob();
            int gen = Interlocked.Increment(ref previewGen);
            if (job == null)
            {
                viewWmf = null; viewJob = null; previewJob = null;
                SetOriginal(null, null);
                if (mode != ToolMode.None) mode = ToolMode.None;
                RenderView(); UpdateTools();
                SetNeeded(null, null, 0);
                lblInfo.Text = "Bild hinzufügen, um eine Vorschau zu sehen.";
                return;
            }
            string path = job.Input, name = job.Display;
            ConvertOptions o = GetOptions();
            job.ApplyTo(o);
            if (mode == ToolMode.Crop) o.Crop = cropBox;   // the frame being edited, live
            Job shownJob = job;
            string haveOrig = origPath;
            if (origPath != path) { SetOriginal(null, null); }
            lblInfo.Text = "Vorschau wird berechnet ...";

            ThreadPool.QueueUserWorkItem(delegate
            {
                byte[] result = null; int rw = 0, rh = 0, rbg = 0xFFFFFF; string info, warn = null;
                Bitmap orig = null;
                RectangleF shownSource = new RectangleF(0, 0, 1, 1);
                List<int> needRgb = null, needLook = null; List<string> needLbl = null;
                lock (previewLock)
                {
                    if (gen != Volatile.Read(ref previewGen)) return;
                    try
                    {
                        if (cachePath != path)
                        {
                            if (cache != null) cache.Dispose();
                            cache = null; cachePath = null;
                            cache = Converter.Load(path);
                            cachePath = path;
                        }
                        if (haveOrig != path) orig = MakeOriginal(cache);
                        double pwMm, phMm;
                        Converter.PrintSize(cache, o, out pwMm, out phMm);
                        if (Math.Max(pwMm, phMm) > Converter.LargeMm)
                            warn = "ACHTUNG: sehr groß (" + Converter.SizeText(pwMm, phMm) + ")! Für Etiketten unter \u201EGröße\u201C die Breite in mm eintragen.";
                        ConvertResult r = Converter.Convert(cache, o);
                        // the preview shows how the real ribbons look (e.g. teal instead of screen green)
                        result = Converter.WithRealColors(r); rw = r.PixelWidth; rh = r.PixelHeight; rbg = r.PreviewBackground;
                        info = string.Format("{0}\nDruckgröße {4:0.0} x {5:0.0} mm   ({1} x {2} Punkte, {3:0.#} dpi, WMF {6}{7})",
                            name, r.PixelWidth, r.PixelHeight, r.Dpi, r.WidthMm, r.HeightMm, FormatBytes(r.Wmf.Length),
                            r.IsVector ? ", Vektor " + r.Shapes + " Formen" : ", Pixelbild");
                        if (r.InkSummary != null) { needRgb = r.InkRgbs; needLook = r.InkLooks; needLbl = r.InkLabels; }
                        shownSource = r.SourceRect;
                    }
                    catch (Exception ex)
                    {
                        info = name + "\nKeine Vorschau möglich: " + Program.ErrorText(ex);
                    }
                    if (warn != null) info = warn + "\n" + info;
                }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (orig != null)
                        {
                            if (PreviewJob() != null && PreviewJob().Input == path) SetOriginal(orig, path); else orig.Dispose();
                        }
                        if (gen != previewGen) return;
                        if (viewJob != shownJob) { zoomStep = 0; viewCenter = new PointF(0.5f, 0.5f); }
                        viewJob = shownJob;
                        viewWmf = result; viewPxW = rw; viewPxH = rh; viewBg = rbg;
                        RenderView();
                        lblInfo.Text = info;
                        previewJob = shownJob; previewSource = shownSource;
                        UpdateTools();
                        SetNeeded(needLook ?? needRgb, needLbl, o.Material);
                    });
                }
                catch (Exception) { if (orig != null) orig.Dispose(); }
            });
        }

        // ---------- Werkzeuge in der Vorschau: Zuschneiden, Weiß-/Schwarzpunkt, Zoom, Kontrast, Details ----------

        void BuildPreviewTools()
        {
            toolRow = new FlowLayoutPanel();
            toolRow.AutoSize = true;
            toolRow.WrapContents = true;
            toolRow.Padding = new Padding(0, P(4), 0, 0);

            btnCrop = MakeToolButton("Zuschneiden...", delegate { StartCrop(); });
            new ToolTip().SetToolTip(btnCrop, "Zeigt das ganze Bild mit einem Rahmen. Rahmen ziehen, verschieben oder an den Ecken\n" +
                "größer/kleiner machen, dann „Übernehmen“. Nur dieser Teil wird umgewandelt.");
            btnResetCrop = MakeToolButton("Ganzes Bild", delegate { mode = ToolMode.None; ResetCrop(); });
            new ToolTip().SetToolTip(btnResetCrop, "Zuschnitt aufheben: das ganze Bild verwenden.");
            btnPickWhite = MakeToolButton("Weißpunkt", delegate { StartPick(ToolMode.PickWhite); });
            new ToolTip().SetToolTip(btnPickWhite, "Danach im Bild auf eine Stelle klicken, die reines Weiß (nicht gedruckt) werden soll,\n" +
                "z. B. die Sonne. Alles, was so hell oder heller ist, wird weiß.");
            swWhite = MakeSwatch();
            btnPickBlack = MakeToolButton("Schwarzpunkt", delegate { StartPick(ToolMode.PickBlack); });
            new ToolTip().SetToolTip(btnPickBlack, "Danach im Bild auf eine Stelle klicken, die reines Schwarz werden soll.\n" +
                "Alles, was so dunkel oder dunkler ist, wird voll schwarz gedruckt.");
            swBlack = MakeSwatch();
            Label sep = MakeLabel("Zoom:");
            sep.Margin = new Padding(P(14), P(7), P(2), 0);
            btnZoomOut = MakeToolButton("−", delegate { ZoomBy(-1, Point.Empty); });
            btnZoomIn = MakeToolButton("+", delegate { ZoomBy(+1, Point.Empty); });
            btnZoomFit = MakeToolButton("ganz", delegate { zoomStep = 0; viewCenter = new PointF(0.5f, 0.5f); RenderView(); UpdateTools(); });
            btnZoomFit.MinimumSize = new Size(P(44), 0);
            new ToolTip().SetToolTip(btnZoomFit, "Zeigt wieder das ganze Bild.");
            new ToolTip().SetToolTip(btnZoomIn, "Vergrößern (auch mit dem Mausrad). Vergrößert lässt sich das Bild mit der Maus verschieben.");
            lblModeHint = MakeLabel("");
            lblModeHint.ForeColor = AccentColor;
            lblModeHint.Font = new Font(Font, FontStyle.Bold);
            btnModeOk = MakeToolButton("Übernehmen", delegate { ApplyCrop(); });
            StyleButton(btnModeOk, true);
            btnModeCancel = MakeToolButton("Abbrechen", delegate { CancelMode(); });
            foreach (Button b in new Button[] { btnZoomOut, btnZoomIn }) b.MinimumSize = new Size(P(30), 0);
            toolRow.Controls.AddRange(new Control[] { btnCrop, btnPickWhite, swWhite, btnPickBlack, swBlack,
                lblModeHint, btnResetCrop, btnModeOk, btnModeCancel });
            zoomRow = new FlowLayoutPanel();
            zoomRow.AutoSize = true;
            zoomRow.WrapContents = true;
            zoomRow.Padding = new Padding(0, P(4), 0, 0);
            sep.Margin = new Padding(P(2), P(7), P(2), 0);
            btnPopOut = MakeToolButton("Großansicht", delegate { TogglePopOut(); });
            btnPopOut.Margin = new Padding(P(14), P(2), P(2), P(2));
            new ToolTip().SetToolTip(btnPopOut, "Vorschau in einem eigenen, großen Fenster (z. B. auf dem zweiten Bildschirm).\n" +
                "Auch per Doppelklick auf ein Vorschaubild.");
            zoomRow.Controls.AddRange(new Control[] { sep, btnZoomOut, btnZoomFit, btnZoomIn, btnPopOut });

            adjustRow = new FlowLayoutPanel();
            adjustRow.Dock = DockStyle.Bottom;
            adjustRow.AutoSize = true;
            adjustRow.WrapContents = true;
            tbContrast = new FluentSlider();
            tbContrast.Minimum = -50; tbContrast.Maximum = 100; tbContrast.Value = 0;
            tbContrast.SmallChange = 5; tbContrast.LargeChange = 10;
            tbContrast.Width = P(120); tbContrast.AutoSize = false; tbContrast.Height = P(28);
            lblContrastVal = MakeLabel("0");
            lblContrastVal.AutoSize = false; lblContrastVal.Width = P(40);
            tbContrast.ValueChanged += delegate { lblContrastVal.Text = (tbContrast.Value > 0 ? "+" : "") + tbContrast.Value; OnAdjustChanged(); };
            new ToolTip().SetToolTip(tbContrast, "Kontrast: helle Stellen heller, dunkle dunkler.");
            tbDetails = new FluentSlider();
            tbDetails.Minimum = 0; tbDetails.Maximum = 100; tbDetails.Value = 0;
            tbDetails.SmallChange = 5; tbDetails.LargeChange = 10;
            tbDetails.Width = P(120); tbDetails.AutoSize = false; tbDetails.Height = P(28);
            lblDetailsVal = MakeLabel("0");
            lblDetailsVal.AutoSize = false; lblDetailsVal.Width = P(40);
            tbDetails.ValueChanged += delegate { lblDetailsVal.Text = tbDetails.Value.ToString(); OnAdjustChanged(); };
            new ToolTip().SetToolTip(tbDetails, "Feine Details hervorheben: dünne Linien und kleine Formen bleiben im Punkteraster sichtbar\n" +
                "(z. B. kleine dunkle Figuren vor einem farbigen Himmel).");
            btnResetAdjust = MakeToolButton("Bild zurücksetzen", delegate { ResetAdjust(); });
            new ToolTip().SetToolTip(btnResetAdjust, "Weißpunkt, Schwarzpunkt, Kontrast und Details dieses Bildes zurücksetzen (der Zuschnitt bleibt).");
            Label lc = MakeLabel("Kontrast:"), ld = MakeLabel("   Details:");
            adjustRow.Controls.AddRange(new Control[] { lc, tbContrast, lblContrastVal, ld, tbDetails, lblDetailsVal, btnResetAdjust });
            UpdateTools();
        }

        // a view with its title on top and its tools below
        Panel MakePane(string title, Control canvas, Control bar)
        {
            Panel p = new Panel();
            Label cap = MakeLabel(title);
            cap.Font = new Font(Font, FontStyle.Bold);
            cap.AutoSize = false; cap.Height = P(24); cap.Dock = DockStyle.Top;
            cap.TextAlign = ContentAlignment.BottomLeft;
            canvas.Dock = DockStyle.Fill;
            bar.Dock = DockStyle.Bottom;
            p.Controls.Add(canvas); p.Controls.Add(bar); p.Controls.Add(cap);   // docked in reverse order: title, tools, picture
            return p;
        }

        // Preview in its own large window (and back). The same controls move over, so everything works the same there.
        void TogglePopOut()
        {
            if (popForm != null) { popForm.Close(); return; }
            Form f = new Form();
            f.Text = "Vorschau - WMF-Konverter V" + Program.VersionText;
            f.Font = Font; f.ForeColor = ForeColor; f.BackColor = PageColor;
            try { f.Icon = Icon; } catch (Exception) { }
            f.HandleCreated += delegate { Fluent.StyleTitleBar(f); };
            f.ShowInTaskbar = true;
            f.KeyPreview = true;
            f.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Escape && mode == ToolMode.None) f.Close(); };
            f.StartPosition = FormStartPosition.Manual;
            f.MinimumSize = new Size(P(600), P(450));
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            Rectangle b = popBounds;
            if (b.IsEmpty || !Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(b)))
                b = new Rectangle(wa.X + wa.Width / 12, wa.Y + wa.Height / 14, wa.Width * 10 / 12, wa.Height * 12 / 14);
            f.Bounds = b;
            if (popMax) f.WindowState = FormWindowState.Maximized;
            Panel content = new Panel();
            content.Dock = DockStyle.Fill;
            content.Padding = new Padding(P(12));
            int adjustIndex = adjustRow.Parent.Controls.GetChildIndex(adjustRow);
            Control adjustParent = adjustRow.Parent;
            viewsHost.Controls.Remove(views);
            adjustParent.Controls.Remove(adjustRow);
            content.Controls.Add(views);
            content.Controls.Add(adjustRow);
            f.Controls.Add(content);
            popPlaceholder.Visible = true;
            f.FormClosed += delegate
            {
                popMax = f.WindowState == FormWindowState.Maximized;
                popBounds = f.WindowState == FormWindowState.Normal ? f.Bounds : f.RestoreBounds;
                content.Controls.Remove(views);
                content.Controls.Remove(adjustRow);
                viewsHost.Controls.Add(views);
                views.BringToFront();
                popPlaceholder.Visible = false;
                adjustParent.Controls.Add(adjustRow);
                adjustParent.Controls.SetChildIndex(adjustRow, adjustIndex);
                popForm = null;
                UpdateTools();
                viewTimer.Stop(); viewTimer.Start();
                Activate();
            };
            popForm = f;
            f.Show(this);
            UpdateTools();
            viewTimer.Stop(); viewTimer.Start();
        }

        Panel MakeSwatch()
        {
            Panel sw = new Panel();
            sw.Size = new Size(P(18), P(18));
            sw.Margin = new Padding(0, P(9), P(8), 0);
            sw.BorderStyle = BorderStyle.FixedSingle;
            sw.Visible = false;
            return sw;
        }

        // shows the buttons that fit the current mode and the selected file's settings
        void UpdateTools()
        {
            if (toolRow == null) return;
            Job j = previewJob;
            bool has = j != null && viewWmf != null && !converting;
            bool hasOrig = j != null && origBmp != null && origPath == j.Input && !converting;
            bool normal = mode == ToolMode.None;
            toolRow.SuspendLayout();
            foreach (Control c in toolRow.Controls) c.Visible = normal;
            lblModeHint.Visible = btnModeCancel.Visible = !normal;
            btnModeOk.Visible = mode == ToolMode.Crop;
            btnResetCrop.Visible = mode == ToolMode.Crop && j != null && !j.Crop.IsEmpty;
            btnCrop.Text = j != null && !j.Crop.IsEmpty ? "Zuschnitt ändern..." : "Zuschneiden...";
            if (normal)
            {
                swWhite.Visible = j != null && j.WhitePoint >= 0;
                swBlack.Visible = j != null && j.BlackPoint >= 0;
                if (j != null && j.WhitePoint >= 0) swWhite.BackColor = Color.FromArgb(j.WhitePoint | unchecked((int)0xFF000000));
                if (j != null && j.BlackPoint >= 0) swBlack.BackColor = Color.FromArgb(j.BlackPoint | unchecked((int)0xFF000000));
                lblModeHint.Visible = btnModeOk.Visible = btnModeCancel.Visible = btnResetCrop.Visible = false;
            }
            else if (mode == ToolMode.Crop) lblModeHint.Text = "Rahmen ziehen/verschieben, Ecken = Größe";
            else lblModeHint.Text = mode == ToolMode.PickWhite ? "Ins Original klicken: diese Stelle wird WEISS"
                                                                : "Ins Original klicken: diese Stelle wird SCHWARZ";
            toolRow.ResumeLayout();
            foreach (Button b in new Button[] { btnZoomIn, btnZoomOut, btnZoomFit }) b.Enabled = has;
            foreach (Button b in new Button[] { btnCrop, btnPickWhite, btnPickBlack }) b.Enabled = hasOrig;
            btnZoomOut.Enabled = has && zoomStep > 0;
            btnZoomFit.Enabled = has && zoomStep > 0;
            btnZoomIn.Enabled = has && ViewScale() * 2 <= 16;
            btnZoomFit.Text = zoomStep == 0 ? "ganz" : (1 << zoomStep) + "x";
            btnPopOut.Text = popForm == null ? "Großansicht" : "Zurück";
            if (views != null) views.PerformLayout();
            adjustRow.Enabled = j != null && !converting;
            btnResetAdjust.Enabled = j != null && j.Adjusted;
            preview.Cursor = zoomStep > 0 ? Cursors.SizeAll : Cursors.Default;
            origView.Cursor = mode != ToolMode.None ? Cursors.Cross : Cursors.Default;
            origView.Invalidate();
        }

        // the selected file changed: show its own adjustments, leave any tool mode
        void OnJobSelected()
        {
            if (mode != ToolMode.None) mode = ToolMode.None;
            Job j = PreviewJob();
            loadingJob = true;
            try
            {
                tbContrast.Value = j != null ? j.Contrast : 0;
                tbDetails.Value = j != null ? j.Details : 0;
            }
            finally { loadingJob = false; }
        }

        void OnAdjustChanged()
        {
            if (loadingJob) return;
            Job j = PreviewJob();
            if (j == null) return;
            j.Contrast = tbContrast.Value;
            j.Details = tbDetails.Value;
            MarkJob(j);
            SchedulePreview();
        }

        void ResetAdjust()
        {
            Job j = PreviewJob();
            if (j == null) return;
            j.WhitePoint = j.BlackPoint = -1;
            j.WhitePos = j.BlackPos = new PointF(-1, -1);
            loadingJob = true;
            try { tbContrast.Value = 0; tbDetails.Value = 0; } finally { loadingJob = false; }
            j.Contrast = j.Details = 0;
            MarkJob(j);
            lblStatus.Text = "Bild-Anpassungen zurückgesetzt.";
            SchedulePreview();
        }

        // ---- view geometry: where the whole result picture lies on the preview (may be larger when zoomed) ----

        double FitScale()
        {
            if (viewPxW <= 0 || viewPxH <= 0) return 1;
            int bw = Math.Max(16, preview.ClientSize.Width - P(16)), bh = Math.Max(16, preview.ClientSize.Height - P(16));
            double s = Math.Min((double)bw / viewPxW, (double)bh / viewPxH);
            if (s > 1) s = Math.Max(1, Math.Floor(s));   // small pictures: whole-number zoom, crisp dots
            return s;
        }

        double ViewScale() { return FitScale() * (1 << zoomStep); }

        RectangleF ImageOnScreen()
        {
            double s = ViewScale();
            double w = Math.Max(1, Math.Round(viewPxW * s)), h = Math.Max(1, Math.Round(viewPxH * s));
            int cw = preview.ClientSize.Width, ch = preview.ClientSize.Height;
            double left = w <= cw ? Math.Floor((cw - w) / 2) : Math.Round(cw / 2.0 - viewCenter.X * w);
            double top = h <= ch ? Math.Floor((ch - h) / 2) : Math.Round(ch / 2.0 - viewCenter.Y * h);
            if (w > cw) left = Math.Min(0, Math.Max(cw - w, left));
            if (h > ch) top = Math.Min(0, Math.Max(ch - h, top));
            return new RectangleF((float)left, (float)top, (float)w, (float)h);
        }

        // keeps the view centre inside the range the picture can actually be shown at
        void ClampCenter()
        {
            if (viewPxW <= 0) return;
            RectangleF r = ImageOnScreen();
            int cw = preview.ClientSize.Width, ch = preview.ClientSize.Height;
            viewCenter = new PointF(r.Width > cw ? (float)((cw / 2.0 - r.X) / r.Width) : 0.5f,
                                    r.Height > ch ? (float)((ch / 2.0 - r.Y) / r.Height) : 0.5f);
        }

        // draws the visible part of the result in the background (zoomed: only the window, never the whole picture)
        void RenderView()
        {
            if (viewWmf == null || viewPxW <= 0)
            {
                viewGen++;
                if (viewBmp != null) { viewBmp.Dispose(); viewBmp = null; }
                preview.Invalidate();
                return;
            }
            RectangleF r = ImageOnScreen();
            Rectangle full = new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
            Rectangle vis = Rectangle.Intersect(full, preview.ClientRectangle);
            if (vis.Width <= 0 || vis.Height <= 0) return;
            byte[] wmf = viewWmf; int bg = viewBg, dots = viewPxW; bool smooth = full.Width < viewPxW;
            int gen = ++viewGen;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Bitmap b = null;
                try { b = Converter.RenderView(wmf, full.Width, full.Height, vis.X - full.X, vis.Y - full.Y, vis.Width, vis.Height, bg, smooth, dots); }
                catch (Exception) { }
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        if (gen != viewGen || b == null) { if (b != null) b.Dispose(); return; }
                        if (viewBmp != null) viewBmp.Dispose();
                        viewBmp = b; viewBmpPos = vis.Location;
                        preview.Invalidate();
                    });
                }
                catch (Exception) { if (b != null) b.Dispose(); }
            });
        }

        void ZoomBy(int delta, Point at)
        {
            if (viewWmf == null) return;
            int ns = Math.Max(0, zoomStep + delta);
            while (ns > zoomStep && FitScale() * (1 << ns) > 16) ns--;   // at most 16 screen pixels per printer dot
            if (ns == zoomStep) return;
            int cw = preview.ClientSize.Width, ch = preview.ClientSize.Height;
            if (at == Point.Empty) at = new Point(cw / 2, ch / 2);
            RectangleF r = ImageOnScreen();
            float fx = (at.X - r.X) / r.Width, fy = (at.Y - r.Y) / r.Height;   // picture point under the mouse stays there
            zoomStep = ns;
            if (zoomStep == 0) viewCenter = new PointF(0.5f, 0.5f);
            else
            {
                double s = ViewScale(), w = viewPxW * s, h = viewPxH * s;
                viewCenter = new PointF((float)((cw / 2.0 - (at.X - fx * w)) / w), (float)((ch / 2.0 - (at.Y - fy * h)) / h));
                ClampCenter();
            }
            if (viewBmp != null) { viewBmp.Dispose(); viewBmp = null; }
            RenderView();
            UpdateTools();
        }

        void OnPreviewWheel(object sender, MouseEventArgs e)
        {
            ZoomBy(e.Delta > 0 ? +1 : -1, e.Location);
        }

        // ---- Original (left view): whole source picture; cropping and white/black point are chosen here ----

        // where the original picture lies on the left view (fitted, centred)
        RectangleF OrigRect()
        {
            if (origBmp == null) return RectangleF.Empty;
            int cw = origView.ClientSize.Width - P(12), ch = origView.ClientSize.Height - P(12);
            if (cw < 8 || ch < 8) return RectangleF.Empty;
            double s = Math.Min((double)cw / origBmp.Width, (double)ch / origBmp.Height);
            float w = (float)(origBmp.Width * s), h = (float)(origBmp.Height * s);
            return new RectangleF((float)Math.Floor((origView.ClientSize.Width - w) / 2), (float)Math.Floor((origView.ClientSize.Height - h) / 2), w, h);
        }

        PointF OrigToSource(Point pt)
        {
            RectangleF r = OrigRect();
            if (r.Width <= 0) return new PointF(-1, -1);
            return new PointF((pt.X - r.X) / r.Width, (pt.Y - r.Y) / r.Height);
        }

        RectangleF SourceToOrig(RectangleF src)
        {
            RectangleF r = OrigRect();
            return RectangleF.FromLTRB(r.X + src.Left * r.Width, r.Y + src.Top * r.Height, r.X + src.Right * r.Width, r.Y + src.Bottom * r.Height);
        }

        void SetOriginal(Bitmap b, string path)
        {
            if (origBmp != null) origBmp.Dispose();
            origBmp = b; origPath = path;
            origView.Invalidate();
        }

        // ---- zuschneiden ----

        void StartCrop()
        {
            Job j = PreviewJob();
            if (j == null || origBmp == null) return;
            // start with the current crop, or the part the auto-crop found, or a frame a bit inside the picture
            if (!j.Crop.IsEmpty) cropBox = j.Crop;
            else if (previewSource.Width < 0.995f || previewSource.Height < 0.995f) cropBox = previewSource;
            else cropBox = new RectangleF(0.05f, 0.05f, 0.9f, 0.9f);
            mode = ToolMode.Crop;
            UpdateTools();
            lblStatus.Text = "Zuschneiden: im Original den Rahmen anpassen - rechts erscheint das Ergebnis. Dann „Übernehmen“.";
            SchedulePreview();   // the result follows the frame
            origView.Invalidate();
        }

        void ApplyCrop()
        {
            Job j = PreviewJob();
            if (j == null) { CancelMode(); return; }
            RectangleF c = RectangleF.Intersect(cropBox, new RectangleF(0, 0, 1, 1));
            bool whole = c.Width >= 0.998f && c.Height >= 0.998f;
            j.Crop = whole || c.Width <= 0 || c.Height <= 0 ? RectangleF.Empty : c;
            mode = ToolMode.None;
            MarkJob(j);
            lblStatus.Text = j.Crop.IsEmpty ? "Ganzes Bild wird verwendet." : "Zugeschnitten. „Zuschnitt ändern“ → „Ganzes Bild“ hebt es wieder auf.";
            UpdateTools();
            SchedulePreview();
            origView.Invalidate();
        }

        void CancelMode()
        {
            bool crop = mode == ToolMode.Crop;
            mode = ToolMode.None;
            UpdateTools();
            lblStatus.Text = "Abgebrochen.";
            if (crop) SchedulePreview();
            origView.Invalidate();
        }

        void ResetCrop()
        {
            Job j = PreviewJob();
            if (j == null) return;
            j.Crop = RectangleF.Empty;
            MarkJob(j);
            lblStatus.Text = "Zuschnitt aufgehoben.";
            UpdateTools();
            SchedulePreview();
            origView.Invalidate();
        }

        // ---- weiß-/schwarzpunkt ----

        void StartPick(ToolMode m)
        {
            if (PreviewJob() == null || origBmp == null) return;
            mode = m;
            UpdateTools();
            lblStatus.Text = m == ToolMode.PickWhite ? "Weißpunkt: im Original auf eine helle Stelle klicken (z. B. die Sonne)."
                                                     : "Schwarzpunkt: im Original auf eine dunkle Stelle klicken.";
        }

        void PickAt(Point pt)
        {
            Job j = PreviewJob();
            PointF s = OrigToSource(pt);
            if (j == null || s.X < 0 || s.Y < 0 || s.X > 1 || s.Y > 1) return;   // clicked beside the picture: stay in the mode
            int rgb = -1;
            if (!Monitor.TryEnter(previewLock, 5000)) { lblStatus.Text = "Vorschau wird noch berechnet - bitte noch einmal klicken."; return; }
            try
            {
                if (cache != null && cachePath == j.Input)
                {
                    if (cache.Vector != null) rgb = Tone.Sample(cache.Vector, s.X * cache.Vector.WidthMm, s.Y * cache.Vector.HeightMm);
                    else if (cache.Bitmap != null) rgb = Tone.Sample(cache.Bitmap, s.X, s.Y);
                }
            }
            finally { Monitor.Exit(previewLock); }
            if (rgb < 0) { lblStatus.Text = "Farbe konnte nicht gelesen werden - bitte noch einmal versuchen."; return; }
            if (mode == ToolMode.PickWhite) { j.WhitePoint = rgb; j.WhitePos = s; } else { j.BlackPoint = rgb; j.BlackPos = s; }
            lblStatus.Text = string.Format("{0} gesetzt (Farbe #{1:X6}). „Bild zurücksetzen“ nimmt es zurück.",
                mode == ToolMode.PickWhite ? "Weißpunkt" : "Schwarzpunkt", rgb);
            mode = ToolMode.None;
            MarkJob(j);
            UpdateTools();
            SchedulePreview();
            origView.Invalidate();
        }

        // ---- maus: Original ----

        const int HandleNone = -1;

        // 0..7 = handles (corners, then edges), 8 = inside, -1 = outside
        int HitCrop(Point pt)
        {
            RectangleF b = SourceToOrig(cropBox);
            float t = P(8);
            float[] hx = { b.Left, b.Right, b.Right, b.Left, (b.Left + b.Right) / 2, b.Right, (b.Left + b.Right) / 2, b.Left };
            float[] hy = { b.Top, b.Top, b.Bottom, b.Bottom, b.Top, (b.Top + b.Bottom) / 2, b.Bottom, (b.Top + b.Bottom) / 2 };
            for (int i = 0; i < 8; i++) if (Math.Abs(pt.X - hx[i]) <= t && Math.Abs(pt.Y - hy[i]) <= t) return i;
            if (b.Contains(pt)) return 8;
            return HandleNone;
        }

        static readonly Cursor[] HandleCursors = { Cursors.SizeNWSE, Cursors.SizeNESW, Cursors.SizeNWSE, Cursors.SizeNESW,
                                                   Cursors.SizeNS, Cursors.SizeWE, Cursors.SizeNS, Cursors.SizeWE };

        static PointF ClampSource(PointF p)
        {
            return new PointF(Math.Max(0, Math.Min(1, p.X)), Math.Max(0, Math.Min(1, p.Y)));
        }

        void OnOrigMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || origBmp == null) return;
            if (mode == ToolMode.PickWhite || mode == ToolMode.PickBlack) { PickAt(e.Location); return; }
            if (mode != ToolMode.Crop) return;
            dragStart = e.Location;
            int h = HitCrop(e.Location);
            dragBox0 = cropBox;
            if (h == 8) dragKind = 3;
            else if (h >= 0) dragKind = 10 + h;
            else
            {
                dragKind = 2;
                PointF s = ClampSource(OrigToSource(e.Location));
                cropBox = new RectangleF(s.X, s.Y, 0, 0);
            }
        }

        void OnOrigMouseMove(object sender, MouseEventArgs e)
        {
            if (dragKind == 0)
            {
                if (mode == ToolMode.Crop) { int h = HitCrop(e.Location); origView.Cursor = h == 8 ? Cursors.SizeAll : h >= 0 ? HandleCursors[h] : Cursors.Cross; }
                return;
            }
            if (dragKind < 2) return;
            PointF s = ClampSource(OrigToSource(e.Location));
            PointF s0 = OrigToSource(dragStart);
            RectangleF b = dragBox0;
            if (dragKind == 2)
                cropBox = RectangleF.FromLTRB(Math.Min(s0.X, s.X), Math.Min(s0.Y, s.Y), Math.Max(s0.X, s.X), Math.Max(s0.Y, s.Y));
            else if (dragKind == 3)
            {
                float dx = s.X - s0.X, dy = s.Y - s0.Y;
                dx = Math.Max(-b.X, Math.Min(1 - b.Right, dx));
                dy = Math.Max(-b.Y, Math.Min(1 - b.Bottom, dy));
                cropBox = new RectangleF(b.X + dx, b.Y + dy, b.Width, b.Height);
            }
            else
            {
                int h = dragKind - 10;
                float l = b.Left, t = b.Top, rr = b.Right, bt = b.Bottom;
                if (h == 0 || h == 3 || h == 7) l = s.X;
                if (h == 1 || h == 2 || h == 5) rr = s.X;
                if (h == 0 || h == 1 || h == 4) t = s.Y;
                if (h == 2 || h == 3 || h == 6) bt = s.Y;
                cropBox = RectangleF.FromLTRB(Math.Min(l, rr), Math.Min(t, bt), Math.Max(l, rr), Math.Max(t, bt));
            }
            origView.Invalidate();
        }

        void OnOrigMouseUp(object sender, MouseEventArgs e)
        {
            if (dragKind < 2) return;
            if (dragKind == 2)
            {
                RectangleF sb = SourceToOrig(cropBox);
                if (sb.Width < 6 || sb.Height < 6) cropBox = dragBox0;   // a click, not a frame: keep the old one
            }
            dragKind = 0;
            origView.Invalidate();
            SchedulePreview();   // the result on the right follows the frame
        }

        void OnOrigPaint(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (origBmp == null)
            {
                if (PreviewJob() != null)
                    TextRenderer.DrawText(g, "wird geladen ...", Font, origView.ClientRectangle, HintColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            RectangleF img = OrigRect();
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(origBmp, img);
            g.PixelOffsetMode = PixelOffsetMode.Default;
            Job j = PreviewJob();
            if (j == null) return;
            // crop: while editing the frame with handles; otherwise the applied crop as a thin frame
            RectangleF? frame = mode == ToolMode.Crop ? cropBox : !j.Crop.IsEmpty ? j.Crop : (RectangleF?)null;
            if (frame != null)
            {
                RectangleF b = SourceToOrig(frame.Value);
                using (Region outside = new Region(img))
                using (SolidBrush shade = new SolidBrush(Color.FromArgb(mode == ToolMode.Crop ? 140 : 100, 30, 30, 30)))
                {
                    outside.Exclude(b);
                    g.FillRegion(shade, outside);
                }
                using (Pen pen = new Pen(AccentColor, 2f))
                {
                    if (mode != ToolMode.Crop) pen.DashStyle = DashStyle.Dash;
                    g.DrawRectangle(pen, b.X, b.Y, b.Width, b.Height);
                }
                if (mode == ToolMode.Crop)
                {
                    float hs = P(5);
                    float[] hx = { b.Left, b.Right, b.Right, b.Left, (b.Left + b.Right) / 2, b.Right, (b.Left + b.Right) / 2, b.Left };
                    float[] hy = { b.Top, b.Top, b.Bottom, b.Bottom, b.Top, (b.Top + b.Bottom) / 2, b.Bottom, (b.Top + b.Bottom) / 2 };
                    using (Pen hp = new Pen(AccentColor, 1.5f))
                        for (int i = 0; i < 8; i++)
                        {
                            g.FillRectangle(Brushes.White, hx[i] - hs, hy[i] - hs, 2 * hs, 2 * hs);
                            g.DrawRectangle(hp, hx[i] - hs, hy[i] - hs, 2 * hs, 2 * hs);
                        }
                }
            }
            // picked points: small rings (white ring = white point, black ring = black point)
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (j.WhitePoint >= 0 && j.WhitePos.X >= 0) DrawPickMark(g, img, j.WhitePos, Color.White, Color.Black);
            if (j.BlackPoint >= 0 && j.BlackPos.X >= 0) DrawPickMark(g, img, j.BlackPos, Color.Black, Color.White);
        }

        void DrawPickMark(Graphics g, RectangleF img, PointF at, Color ring, Color outline)
        {
            float x = img.X + at.X * img.Width, y = img.Y + at.Y * img.Height, r = P(7);
            using (Pen o = new Pen(outline, P(5))) g.DrawEllipse(o, x - r, y - r, 2 * r, 2 * r);
            using (Pen p = new Pen(ring, P(3))) g.DrawEllipse(p, x - r, y - r, 2 * r, 2 * r);
        }

        // ---- maus: Ergebnis (rechts) - vergrößert verschieben ----

        void OnPreviewMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || viewWmf == null || zoomStep == 0) return;
            dragStart = e.Location; dragKind = 1; dragCenter0 = viewCenter;
        }

        void OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (dragKind != 1) return;
            RectangleF r = ImageOnScreen();
            viewCenter = new PointF(dragCenter0.X - (e.X - dragStart.X) / r.Width, dragCenter0.Y - (e.Y - dragStart.Y) / r.Height);
            ClampCenter();
            // move the picture right away; the sharp version follows when the mouse rests
            RectangleF now = ImageOnScreen();
            viewBmpPos = new Point(viewBmpPos.X + (int)now.X - lastPanX, viewBmpPos.Y + (int)now.Y - lastPanY);
            lastPanX = (int)now.X; lastPanY = (int)now.Y;
            preview.Invalidate();
            viewTimer.Stop(); viewTimer.Start();
        }
        int lastPanX, lastPanY;

        void OnPreviewMouseUp(object sender, MouseEventArgs e)
        {
            if (dragKind != 1) return;
            dragKind = 0;
            viewTimer.Stop(); RenderView();
        }

        void OnPreviewPaint(object sender, PaintEventArgs e)
        {
            if (viewBmp != null) e.Graphics.DrawImageUnscaled(viewBmp, viewBmpPos);
            if (dragKind != 1) { RectangleF r0 = ImageOnScreen(); lastPanX = (int)r0.X; lastPanY = (int)r0.Y; }
        }

        // the original for the left view: a copy (the cached picture is used by the conversion thread)
        static Bitmap MakeOriginal(LoadedImage img)
        {
            const int MaxPx = 1600;
            if (img.Vector != null) return VectorCompose.RenderOriginal(img.Vector, MaxPx);
            Bitmap src = img.Bitmap;
            double sc = Math.Min(1.0, (double)MaxPx / Math.Max(src.Width, src.Height));
            int w = Math.Max(1, (int)Math.Round(src.Width * sc)), h = Math.Max(1, (int)Math.Round(src.Height * sc));
            Bitmap b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel);
            }
            return b;
        }

        // status column: which entries are cropped or adjusted by hand
        void MarkJob(Job j)
        {
            string text = !j.Crop.IsEmpty && j.Adjusted ? "zugeschnitten, angepasst" : !j.Crop.IsEmpty ? "zugeschnitten" : j.Adjusted ? "angepasst" : "";
            foreach (ListViewItem it in list.Items)
                if (it.Tag == j)
                {
                    string st = it.SubItems[1].Text;
                    if (st == "" || st == "zugeschnitten" || st == "angepasst" || st == "zugeschnitten, angepasst") it.SubItems[1].Text = text;
                }
        }


        static string FormatBytes(long n)
        {
            if (n < 1024) return n + " B";
            if (n < 1024 * 1024) return (n / 1024.0).ToString("0.#") + " KB";
            return (n / (1024.0 * 1024.0)).ToString("0.#") + " MB";
        }

        // ---------- Umwandeln ----------

        void StartConvert()
        {
            if (converting || pptBusy > 0 || list.Items.Count == 0) return;
            string outDir = null;
            if (rbOutFolder.Checked)
            {
                outDir = txtOut.Text.Trim();
                if (outDir.Length == 0) { MessageBox.Show(this, "Bitte einen Ausgabeordner wählen.", Text); return; }
                try { Directory.CreateDirectory(outDir); }
                catch (Exception ex) { MessageBox.Show(this, "Ausgabeordner nicht verwendbar:\n" + ex.Message, Text); return; }
            }
            ConvertOptions o = GetOptions();
            if ((o.Mode == ColorMode.Spot || o.Mode == ColorMode.SpotDither) && o.Inks.Count == 0)
            {
                MessageBox.Show(this, "Bitte mindestens ein vorhandenes Farbband ankreuzen.", Text);
                return;
            }
            SaveSettings();

            List<ListViewItem> items = new List<ListViewItem>();
            foreach (ListViewItem it in list.Items) { items.Add(it); it.SubItems[1].Text = "wartet"; it.ForeColor = SystemColors.WindowText; }
            List<Job> jobs = new List<Job>();
            foreach (ListViewItem it in items) jobs.Add((Job)it.Tag);

            converting = true;
            UpdateEnabled();
            progress.Minimum = 0; progress.Maximum = items.Count; progress.Value = 0;

            Thread t = new Thread(delegate()
            {
                int ok = 0, failed = 0;
                HashSet<string> used = new HashSet<string>();
                for (int i = 0; i < jobs.Count; i++)
                {
                    int idx = i;
                    UiAsync(delegate { items[idx].SubItems[1].Text = "wird umgewandelt ..."; lblStatus.Text = "Umwandeln " + (idx + 1) + " von " + jobs.Count + ": " + jobs[idx].Display; });
                    string status; bool good; string saved = null;
                    try
                    {
                        string outPath = Converter.OutputPath(jobs[i], outDir, used);
                        string disp = jobs[i].Display;
                        ConvertOptions oj = o.Clone();
                        jobs[i].ApplyTo(oj);
                        ConvertResult r = Converter.ConvertFile(jobs[i].Input, outPath, oj, delegate(double wMm, double hMm)
                        {
                            DialogResult answer = DialogResult.No;
                            Invoke((MethodInvoker)delegate
                            {
                                answer = MessageBox.Show(this, disp + "\n\nwürde " + Converter.SizeText(wMm, hMm) + " groß werden.\n\n" +
                                    "Für Etiketten ist das meist falsch: unter \u201EGröße\u201C die Breite in mm eintragen (z. B. 50 mm).\n\n" +
                                    "Trotzdem in dieser Größe umwandeln?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                            });
                            return answer == DialogResult.Yes;
                        });
                        status = "OK -> " + Path.GetFileName(outPath);
                        if (r.Separations != null) status += " + " + r.Separations.Count + " Farbauszüge";
                        good = true;
                        saved = outPath;
                        ok++;
                    }
                    catch (OperationCanceledException ex)
                    {
                        status = ex.Message;
                        good = false;
                        failed++;
                    }
                    catch (Exception ex)
                    {
                        status = "FEHLER: " + Program.ErrorText(ex);
                        good = false;
                        failed++;
                    }
                    string st = status; bool g = good; string sv = saved;
                    UiAsync(delegate
                    {
                        if (sv != null) lastOutput = sv;
                        items[idx].SubItems[1].Text = st;
                        items[idx].ForeColor = g ? Color.DarkGreen : Color.Firebrick;
                        progress.Value = idx + 1;
                    });
                }
                int fOk = ok, fFail = failed;
                UiAsync(delegate
                {
                    converting = false;
                    UpdateEnabled();
                    lblStatus.Text = "Fertig: " + fOk + " umgewandelt" + (fFail > 0 ? ", " + fFail + " fehlgeschlagen (siehe Spalte Status)." : ".")
                        + (outDir != null ? "  Gespeichert in " + outDir : "  Gespeichert neben den Quelldateien.")
                        + (fOk > 0 ? "  → „Ordner öffnen“ zeigt die Datei." : "");
                    if (fFail > 0)
                        MessageBox.Show(this, fFail + " von " + (fOk + fFail) + " Datei(en) konnten nicht umgewandelt werden.\n\n" +
                            "Den Grund sehen Sie in der Liste in der Spalte „Status“ (rot).", Text,
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
            });
            t.IsBackground = true;
            t.Start();
        }

        void UiAsync(MethodInvoker m)
        {
            try { if (!IsDisposed) BeginInvoke(m); } catch (Exception) { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Fluent.StyleTitleBar(this);   // Windows 11: title bar in the window color, rounded corners
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            if (popForm != null) { try { popForm.Close(); } catch (Exception) { } }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            previewTimer.Stop();
            lock (previewLock) { if (cache != null) cache.Dispose(); cache = null; }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch (Exception) { }
            base.OnFormClosed(e);
        }
    }

    // The preview surface: double-buffered so zooming and dragging do not flicker; takes focus for the mouse wheel.
    sealed class PreviewCanvas : Panel
    {
        public PreviewCanvas()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
    }

    // Holds the two views (original, result). Puts them side by side or one above the other, whichever shows the
    // pictures larger for the current window size and picture shape.
    sealed class ViewsPanel : Panel
    {
        public Panel A, B;
        public Func<double> Aspect;
        public int Gap = 8;
        bool stacked;

        public ViewsPanel() { DoubleBuffered = true; }

        static int Overhead(Panel p, int w)
        {
            int h = 0;
            foreach (Control c in p.Controls)
                if (c.Dock == DockStyle.Top || c.Dock == DockStyle.Bottom)
                    h += (c is FlowLayoutPanel ? c.GetPreferredSize(new Size(w, 0)).Height : c.Height) + c.Margin.Vertical;
            return h;
        }

        static double FitArea(int w, int h, double a)
        {
            if (w <= 0 || h <= 0) return 0;
            double iw = Math.Min(w, h * a);
            return iw * iw / a;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (A == null || B == null) return;
            int W = ClientSize.Width, H = ClientSize.Height;
            if (W <= 0 || H <= 0) return;
            double a = Aspect != null ? Aspect() : 1;
            if (a <= 0 || double.IsNaN(a) || double.IsInfinity(a)) a = 1;
            int sw = (W - Gap) / 2;
            double side = FitArea(sw, H - Math.Max(Overhead(A, sw), Overhead(B, sw)), a);
            int sh = (H - Gap) / 2;
            double stack = FitArea(W, sh - Math.Max(Overhead(A, W), Overhead(B, W)), a);
            // small hysteresis so it does not flip back and forth at the border
            if (stacked) stacked = stack * 1.08 >= side; else stacked = stack > side * 1.08;
            if (stacked)
            {
                A.Bounds = new Rectangle(0, 0, W, sh);
                B.Bounds = new Rectangle(0, sh + Gap, W, H - sh - Gap);
            }
            else
            {
                A.Bounds = new Rectangle(0, 0, sw, H);
                B.Bounds = new Rectangle(sw + Gap, 0, W - sw - Gap, H);
            }
        }
    }
}
