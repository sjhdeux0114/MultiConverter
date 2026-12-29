using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Reflection;
using MultiConverter.Models;
using MultiConverter.Services;
using MultiConverter.UI;

namespace MultiConverter;

public sealed class MainForm : Form
{
    private const int ColType = 0;
    private const int ColFileName = 1;
    private const int ColOutputName = 2;
    private const int ColOriginal = 3;
    private const int ColTargetFormat = 4;
    private const int ColStatus = 5;
    private const int ColRemove = 6;
    private const string RowDragFormat = "MultiConverter.RowReorder";

    private readonly List<FileItem> _items = [];
    private readonly bool _hasFfmpeg;
    private CancellationTokenSource? _cts;
    private bool _isConverting;
    private string? _lastOutputDir;
    private int _dragRowIndex = -1;
    private Point _dragStartPoint;
    private int _dragInsertIndex = -1;

    // Top controls
    private readonly Button _btnAddFiles = new ModernButton();
    private readonly Button _btnMergePdf = new ModernButton();
    private readonly Button _btnAudioEditor = new ModernButton();
    private readonly Button _btnFileTime = new ModernButton();
    private readonly Button _btnMoveUp = new ModernButton();
    private readonly Button _btnMoveDown = new ModernButton();
    private readonly Button _btnClearDone = new ModernButton();
    private readonly Button _btnClearAll = new ModernButton();
    private readonly ComboBox _comboBatchImage = new();
    private readonly ComboBox _comboBatchAudio = new();

    // Center list & empty state overlay
    private readonly DataGridView _grid = new();
    private readonly Label _emptyOverlay = new();

    // Batch rename controls
    private readonly TextBox _txtRenameFind = new();
    private readonly TextBox _txtRenameReplace = new();
    private readonly TextBox _txtRenameAppend = new();
    private readonly Button _btnResetRename = new ModernButton();
    private readonly ToolTip _toolTip = new();

    // Bottom controls
    private readonly CheckBox _chkSameDir = new();
    private readonly TextBox _txtOutDir = new();
    private readonly Button _btnBrowseOut = new ModernButton();
    private readonly Button _btnOpenOut = new ModernButton();
    private readonly Label _lblStatus = new();
    private readonly ProgressBar _progressBar = new();
    private readonly Button _btnConvert = new ModernButton();

    public MainForm()
    {
        _hasFfmpeg = !string.IsNullOrEmpty(MediaConverter.FindFfmpegPath());

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "MultiConverter - 이미지 · 사운드 · PDF 일괄 변환기";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1160, 690);
        MinimumSize = new Size(1020, 520);
        BackColor = ModernTheme.LightCanvas;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        AllowDrop = true;
        LoadAppIcon();

        BuildLayout();
        WireEvents();
        ResumeLayout(false);
        PerformLayout();
        WindowBoundsStore.Attach(this, nameof(MainForm));
        UpdateUiState();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyDpiScaling();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyDpiScaling();
    }

    private void ApplyDpiScaling()
    {
        int rowH = ModernTheme.Scale(this, 42);
        int headerH = ModernTheme.Scale(this, 34);

        _grid.RowTemplate.Height = rowH;
        foreach (DataGridViewRow row in _grid.Rows)
            row.Height = rowH;
        _grid.ColumnHeadersHeight = headerH;

        if (_grid.Columns.Count > ColRemove)
        {
            _grid.Columns[ColType].Width = ModernTheme.Scale(this, 78);
            _grid.Columns[ColType].MinimumWidth = ModernTheme.Scale(this, 72);
            _grid.Columns[ColFileName].MinimumWidth = ModernTheme.Scale(this, 150);
            _grid.Columns[ColOutputName].MinimumWidth = ModernTheme.Scale(this, 160);
            _grid.Columns[ColOriginal].Width = ModernTheme.Scale(this, 118);
            _grid.Columns[ColOriginal].MinimumWidth = ModernTheme.Scale(this, 96);
            _grid.Columns[ColTargetFormat].Width = ModernTheme.Scale(this, 108);
            _grid.Columns[ColTargetFormat].MinimumWidth = ModernTheme.Scale(this, 96);
            _grid.Columns[ColStatus].Width = ModernTheme.Scale(this, 156);
            _grid.Columns[ColStatus].MinimumWidth = ModernTheme.Scale(this, 115);
            _grid.Columns[ColRemove].Width = ModernTheme.Scale(this, 40);
            _grid.Columns[ColRemove].MinimumWidth = ModernTheme.Scale(this, 36);
        }

        ModernTheme.EnsureControlTextsFit(this);
        PerformLayout();
        _grid.Invalidate();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(16),
            BackColor = ModernTheme.LightCanvas
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Toolbar
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // Grid
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Batch Rename
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Output folder
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Action bar

        // --- Row 0: Top Toolbar ---
        var topPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        };
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        var leftButtons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = Padding.Empty
        };

        StylePrimaryButton(_btnAddFiles, "+ 파일 추가", 104);
        StyleAccentButton(_btnMergePdf, "이미지 → PDF 병합", 150);
        StyleSecondaryButton(_btnAudioEditor, "오디오 편집기", 112);
        StyleSecondaryButton(_btnFileTime, "날짜 / 속성 변경", 128);
        StyleSecondaryButton(_btnMoveUp, "▲", 34);
        _btnMoveUp.Margin = new Padding(0, 0, 4, 0);
        StyleSecondaryButton(_btnMoveDown, "▼", 34);
        StyleSecondaryButton(_btnClearDone, "완료 비우기", 96);
        StyleSecondaryButton(_btnClearAll, "전체 비우기", 96);
        _toolTip.SetToolTip(_btnMergePdf, "목록의 모든 이미지를 현재 순서대로 하나의 PDF 파일로 합칩니다.");
        _toolTip.SetToolTip(_btnAudioEditor, "구간 편집, 볼륨, EQ, 페이드인/아웃, 멀티트랙 합성 및 참조 동영상 싱크 편집기를 엽니다.");
        _toolTip.SetToolTip(_btnFileTime, "파일의 만든 날짜, 수정한 날짜, 액세스한 날짜 및 속성을 일괄 변경합니다.");
        _toolTip.SetToolTip(_btnMoveUp, "선택한 항목을 위로 이동 (PDF 페이지 순서 조정)");
        _toolTip.SetToolTip(_btnMoveDown, "선택한 항목을 아래로 이동 (PDF 페이지 순서 조정)");
        leftButtons.Controls.AddRange([_btnAddFiles, _btnMergePdf, _btnAudioEditor, _btnFileTime, _btnMoveUp, _btnMoveDown, _btnClearDone, _btnClearAll]);

        var rightPresets = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = Padding.Empty
        };

        _comboBatchAudio.DropDownStyle = ComboBoxStyle.DropDownList;
        _comboBatchAudio.Width = 104;
        _comboBatchAudio.Margin = new Padding(4, 3, 0, 0);
        _comboBatchAudio.Items.Add("개별 유지");
        _comboBatchAudio.Items.AddRange(FormatCatalog.AudioOutputFormats);
        _comboBatchAudio.SelectedIndex = 0;

        var lblAud = new Label
        {
            Text = "사운드 일괄:",
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(12, 7, 0, 0)
        };

        _comboBatchImage.DropDownStyle = ComboBoxStyle.DropDownList;
        _comboBatchImage.Width = 104;
        _comboBatchImage.Margin = new Padding(4, 3, 0, 0);
        _comboBatchImage.Items.Add("개별 유지");
        _comboBatchImage.Items.AddRange(FormatCatalog.ImageOutputFormats);
        _comboBatchImage.SelectedIndex = 0;

        var lblImg = new Label
        {
            Text = "이미지 일괄:",
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 7, 0, 0)
        };

        // RightToLeft order
        rightPresets.Controls.AddRange([_comboBatchAudio, lblAud, _comboBatchImage, lblImg]);

        topPanel.Controls.Add(leftButtons, 0, 0);
        topPanel.Controls.Add(rightPresets, 1, 0);

        // --- Row 1: Center Grid ---
        var gridHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 10)
        };

        ConfigureGrid();
        gridHost.Controls.Add(_grid);

        _emptyOverlay.Dock = DockStyle.Fill;
        _emptyOverlay.TextAlign = ContentAlignment.MiddleCenter;
        _emptyOverlay.BackColor = Color.White;
        _emptyOverlay.ForeColor = Color.FromArgb(100, 116, 139);
        _emptyOverlay.Font = new Font("Segoe UI", 10.5f, FontStyle.Regular);
        _emptyOverlay.Text =
            "이미지, 사운드, PDF, 문서(HWPX · HWP · DOCX) 파일을 여기에 드래그 앤 드롭하세요\r\n\r\n" +
            "• 이미지(PNG, JPG, WEBP, BMP, GIF, TIFF, ICO...) 포맷 변환 및 여러 장을 1개의 PDF로 병합\r\n" +
            "• PDF → 여러 장의 JPG / PNG / WEBP 이미지로 페이지별 변환\r\n" +
            "• 사운드(MP3, WAV, FLAC, OGG, M4A, AAC, OPUS, WMA...) 일괄 변환\r\n" +
            "• 문서(HWPX · HWP · DOCX) 상호 변환";
        _emptyOverlay.AllowDrop = true;
        gridHost.Controls.Add(_emptyOverlay);
        _emptyOverlay.BringToFront();

        // --- Row 2: Batch Rename Panel ---
        var renameHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(0, 0, 0, 10)
        };

        var renameLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 1,
            AutoSize = true,
            Margin = Padding.Empty
        };
        renameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));          // Title
        renameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));          // Find label
        renameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));      // Find box
        renameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));          // Replace label
        renameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33f));      // Replace box
        renameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));          // Append label
        renameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33f));      // Append box
        renameLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));          // Reset button

        var lblRenameTitle = new Label
        {
            Text = "파일명 변환",
            AutoSize = true,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(30, 41, 59),
            Margin = new Padding(0, 5, 12, 0)
        };

        var lblFind = new Label
        {
            Text = "찾을 문자열:",
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 5, 4, 0)
        };
        _txtRenameFind.Dock = DockStyle.Fill;
        _txtRenameFind.PlaceholderText = "예: _UE5";
        _txtRenameFind.Margin = new Padding(0, 2, 10, 0);

        var lblReplace = new Label
        {
            Text = "바꿀 문자열:",
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 5, 4, 0)
        };
        _txtRenameReplace.Dock = DockStyle.Fill;
        _txtRenameReplace.PlaceholderText = "비우면 삭제 (예: AB)";
        _txtRenameReplace.Margin = new Padding(0, 2, 12, 0);

        var lblAppend = new Label
        {
            Text = "덧붙이기:",
            AutoSize = true,
            ForeColor = Color.FromArgb(71, 85, 105),
            Margin = new Padding(0, 5, 4, 0)
        };
        _txtRenameAppend.Dock = DockStyle.Fill;
        _txtRenameAppend.PlaceholderText = "예: #01 (00,01..) / #001";
        _txtRenameAppend.Margin = new Padding(0, 2, 8, 0);

        StyleSecondaryButton(_btnResetRename, "초기화", 68, 26);
        _btnResetRename.Margin = new Padding(0, 1, 0, 0);

        _toolTip.SetToolTip(_txtRenameFind, "원본 파일명에서 찾아 바꿀 문자열을 입력합니다. (예: _UE5)");
        _toolTip.SetToolTip(_txtRenameReplace, "치환할 문자열을 입력합니다. 비워두면 찾을 문자열이 삭제됩니다.");
        _toolTip.SetToolTip(_txtRenameAppend, "파일명 뒤에 덧붙일 문자열입니다.\n#01 → _00, _01, _02... (2자리)\n#001 → _000, _001, _002... (3자리)");

        renameLayout.Controls.Add(lblRenameTitle, 0, 0);
        renameLayout.Controls.Add(lblFind, 1, 0);
        renameLayout.Controls.Add(_txtRenameFind, 2, 0);
        renameLayout.Controls.Add(lblReplace, 3, 0);
        renameLayout.Controls.Add(_txtRenameReplace, 4, 0);
        renameLayout.Controls.Add(lblAppend, 5, 0);
        renameLayout.Controls.Add(_txtRenameAppend, 6, 0);
        renameLayout.Controls.Add(_btnResetRename, 7, 0);
        renameHost.Controls.Add(renameLayout);

        // --- Row 3: Output Directory ---
        var outPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 4,
            RowCount = 1,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        };
        outPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        outPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        outPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _chkSameDir.Text = "원본 폴더에 저장";
        _chkSameDir.Checked = true;
        _chkSameDir.AutoSize = true;
        _chkSameDir.ForeColor = Color.FromArgb(30, 41, 59);
        _chkSameDir.Margin = new Padding(0, 6, 10, 0);

        _txtOutDir.Dock = DockStyle.Fill;
        _txtOutDir.ReadOnly = true;
        _txtOutDir.PlaceholderText = "출력 폴더를 선택하세요...";
        _txtOutDir.Margin = new Padding(0, 3, 8, 0);

        StyleSecondaryButton(_btnBrowseOut, "폴더 선택...", 96, 28);
        StyleSecondaryButton(_btnOpenOut, "폴더 열기", 88, 28);
        _btnOpenOut.Margin = new Padding(6, 1, 0, 0);
        _btnBrowseOut.Margin = new Padding(0, 1, 0, 0);

        outPanel.Controls.Add(_chkSameDir, 0, 0);
        outPanel.Controls.Add(_txtOutDir, 1, 0);
        outPanel.Controls.Add(_btnBrowseOut, 2, 0);
        outPanel.Controls.Add(_btnOpenOut, 3, 0);

        // --- Row 3: Action Bar ---
        var bottomPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            AutoSize = true,
            Margin = Padding.Empty
        };
        bottomPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        bottomPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190f));
        bottomPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.ForeColor = Color.FromArgb(71, 85, 105);
        _lblStatus.AutoEllipsis = true;

        _progressBar.Dock = DockStyle.Fill;
        _progressBar.Height = 22;
        _progressBar.Margin = new Padding(8, 8, 12, 8);
        _progressBar.Style = ProgressBarStyle.Continuous;

        StylePrimaryButton(_btnConvert, "일괄 변환 시작", 148, 36);
        _btnConvert.Margin = Padding.Empty;

        bottomPanel.Controls.Add(_lblStatus, 0, 0);
        bottomPanel.Controls.Add(_progressBar, 1, 0);
        bottomPanel.Controls.Add(_btnConvert, 2, 0);

        root.Controls.Add(topPanel, 0, 0);
        root.Controls.Add(gridHost, 0, 1);
        root.Controls.Add(renameHost, 0, 2);
        root.Controls.Add(outPanel, 0, 3);
        root.Controls.Add(bottomPanel, 0, 4);

        Controls.Add(root);
    }

    private void LoadAppIcon()
    {
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("MultiConverter.Assets.app.ico");
            if (stream is not null)
                Icon = new Icon(stream);
        }
        catch
        {
            // Ignore icon load failures gracefully
        }
    }

    private void ConfigureGrid()
    {
        _grid.Dock = DockStyle.Fill;
        _grid.BackgroundColor = Color.White;
        _grid.BorderStyle = BorderStyle.None;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _grid.MultiSelect = false;
        _grid.EnableHeadersVisualStyles = false;
        _grid.GridColor = Color.FromArgb(236, 240, 245);
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        _grid.RowTemplate.Height = 42;
        _grid.ColumnHeadersHeight = 34;
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        _grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(245, 247, 250),
            ForeColor = Color.FromArgb(71, 85, 105),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            Padding = new Padding(8, 0, 8, 0),
            SelectionBackColor = Color.FromArgb(245, 247, 250),
            SelectionForeColor = Color.FromArgb(71, 85, 105)
        };
        _grid.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.White,
            ForeColor = Color.FromArgb(15, 23, 42),
            SelectionBackColor = Color.FromArgb(239, 246, 255),
            SelectionForeColor = Color.FromArgb(15, 23, 42),
            Padding = new Padding(8, 0, 8, 0)
        };
        _grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Color.FromArgb(250, 251, 253)
        };
        _grid.AllowDrop = true;

        var colType = new DataGridViewTextBoxColumn
        {
            HeaderText = "유형",
            ReadOnly = true,
            Width = 78,
            MinimumWidth = 72,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };

        var colName = new DataGridViewTextBoxColumn
        {
            HeaderText = "원본 파일명",
            ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 48,
            MinimumWidth = 150,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };

        var colOutputName = new DataGridViewTextBoxColumn
        {
            HeaderText = "변환 후 파일명",
            ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            FillWeight = 52,
            MinimumWidth = 160,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = new DataGridViewCellStyle { ForeColor = Color.FromArgb(30, 64, 175) }
        };

        var colOrig = new DataGridViewTextBoxColumn
        {
            HeaderText = "원본 정보",
            ReadOnly = true,
            Width = 118,
            MinimumWidth = 96,
            SortMode = DataGridViewColumnSortMode.NotSortable,
            DefaultCellStyle = new DataGridViewCellStyle { ForeColor = Color.FromArgb(100, 116, 139) }
        };

        var colTarget = new DataGridViewComboBoxColumn
        {
            HeaderText = "변환 포맷",
            Width = 108,
            MinimumWidth = 96,
            DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox,
            FlatStyle = FlatStyle.Standard,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };

        var colStatus = new DataGridViewTextBoxColumn
        {
            HeaderText = "상태",
            ReadOnly = true,
            Width = 156,
            MinimumWidth = 115,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };

        var colRemove = new DataGridViewButtonColumn
        {
            HeaderText = "",
            Text = "×",
            UseColumnTextForButtonValue = true,
            Width = 40,
            MinimumWidth = 36,
            FlatStyle = FlatStyle.Flat,
            SortMode = DataGridViewColumnSortMode.NotSortable
        };
        colRemove.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        colRemove.DefaultCellStyle.Padding = new Padding(4);

        _grid.Columns.AddRange([colType, colName, colOutputName, colOrig, colTarget, colStatus, colRemove]);

        // Enable double buffering on DataGridView for silky-smooth rendering
        typeof(DataGridView).InvokeMember(
            "DoubleBuffered",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.SetProperty,
            null,
            _grid,
            [true]);
    }

    private static void StylePrimaryButton(Button btn, string text, int width, int height = 32)
    {
        ModernTheme.StyleRoundedButton(btn, text, width, height,
            Color.FromArgb(37, 99, 235), Color.FromArgb(29, 78, 216), Color.White, null, 7, bold: true);
        btn.Margin = new Padding(0, 0, 8, 0);
    }

    private static void StyleAccentButton(Button btn, string text, int width, int height = 32)
    {
        ModernTheme.StyleRoundedButton(btn, text, width, height,
            Color.FromArgb(124, 58, 237), Color.FromArgb(109, 40, 217), Color.White, null, 7, bold: true);
        btn.Margin = new Padding(0, 0, 8, 0);
    }

    private static void StyleSecondaryButton(Button btn, string text, int width, int height = 32)
    {
        ModernTheme.StyleRoundedButton(btn, text, width, height,
            Color.White, Color.FromArgb(241, 245, 249), Color.FromArgb(30, 41, 59), ModernTheme.LightBorder, 7);
        btn.Margin = new Padding(0, 0, 8, 0);
    }

    private void WireEvents()
    {
        _btnAddFiles.Click += (_, _) => OnAddFiles();
        _btnMergePdf.Click += async (_, _) => await OnMergeImagesToPdfAsync();
        _btnAudioEditor.Click += (_, _) => OnOpenAudioEditor();
        _btnFileTime.Click += (_, _) => OnOpenFileTimeDialog();
        _btnMoveUp.Click += (_, _) => MoveSelectedRow(-1);
        _btnMoveDown.Click += (_, _) => MoveSelectedRow(1);
        _btnClearDone.Click += (_, _) => OnClearDone();
        _btnClearAll.Click += (_, _) => OnClearAll();
        _txtRenameFind.TextChanged += (_, _) => RefreshOutputNamePreviews();
        _txtRenameReplace.TextChanged += (_, _) => RefreshOutputNamePreviews();
        _txtRenameAppend.TextChanged += (_, _) => RefreshOutputNamePreviews();
        _btnResetRename.Click += (_, _) => OnResetRename();
        _chkSameDir.CheckedChanged += (_, _) => UpdateOutputDirControls();
        _btnBrowseOut.Click += (_, _) => OnBrowseOutputDir();
        _btnOpenOut.Click += (_, _) => OnOpenOutputDir();
        _btnConvert.Click += async (_, _) => await OnConvertOrCancelAsync();

        _comboBatchImage.SelectedIndexChanged += (_, _) =>
        {
            if (_comboBatchImage.SelectedIndex > 0 && _comboBatchImage.SelectedItem is string fmt)
                ApplyBatchFormat(MediaType.Image, fmt);
        };
        _comboBatchAudio.SelectedIndexChanged += (_, _) =>
        {
            if (_comboBatchAudio.SelectedIndex > 0 && _comboBatchAudio.SelectedItem is string fmt)
                ApplyBatchFormat(MediaType.Audio, fmt);
        };

        // Drag & Drop on Form, Grid, and Empty Overlay (files + row reordering)
        DragEnter += OnDragEnterHandler;
        DragDrop += OnDragDropHandler;
        _grid.DragEnter += OnGridDragEnter;
        _grid.DragOver += OnGridDragOver;
        _grid.DragLeave += (_, _) => ClearDragIndicator();
        _grid.DragDrop += OnGridDragDrop;
        _grid.MouseDown += OnGridMouseDown;
        _grid.MouseMove += OnGridMouseMove;
        _grid.MouseUp += (_, _) => _dragRowIndex = -1;
        _grid.Paint += OnGridPaint;
        _emptyOverlay.DragEnter += OnDragEnterHandler;
        _emptyOverlay.DragDrop += OnDragDropHandler;
        _emptyOverlay.Click += (_, _) => OnAddFiles();

        // Single-click opens per-row ComboBox dropdown immediately
        _grid.CellClick += OnGridCellClick;
        _grid.CellContentClick += OnGridCellContentClick;
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell?.ColumnIndex == ColTargetFormat)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += OnGridCellValueChanged;
        _grid.CellPainting += OnGridCellPainting;
        _grid.DataError += (_, e) => { e.ThrowException = false; };

        FormClosing += (_, _) =>
        {
            _cts?.Cancel();
        };
        Disposed += (_, _) => _toolTip.Dispose();
    }

    private void OnDragEnterHandler(object? sender, DragEventArgs e)
    {
        if (!_isConverting && e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
        else
            e.Effect = DragDropEffects.None;
    }

    private void OnDragDropHandler(object? sender, DragEventArgs e)
    {
        if (_isConverting) return;
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] dropped && dropped.Length > 0)
            AddPaths(dropped);
    }

    private void OnGridMouseDown(object? sender, MouseEventArgs e)
    {
        _dragRowIndex = -1;
        if (_isConverting || e.Button != MouseButtons.Left || _items.Count < 2) return;

        DataGridView.HitTestInfo hit = _grid.HitTest(e.X, e.Y);
        if (hit.Type == DataGridViewHitTestType.Cell
            && hit.RowIndex >= 0
            && hit.ColumnIndex != ColTargetFormat
            && hit.ColumnIndex != ColRemove)
        {
            _dragRowIndex = hit.RowIndex;
            _dragStartPoint = e.Location;
        }
    }

    private void OnGridMouseMove(object? sender, MouseEventArgs e)
    {
        if (_isConverting || _dragRowIndex < 0 || (e.Button & MouseButtons.Left) != MouseButtons.Left)
            return;

        Size dragSize = SystemInformation.DragSize;
        if (Math.Abs(e.X - _dragStartPoint.X) < dragSize.Width / 2
            && Math.Abs(e.Y - _dragStartPoint.Y) < dragSize.Height / 2)
            return;

        int rowIdx = _dragRowIndex;
        _dragRowIndex = -1;

        var data = new DataObject(RowDragFormat, rowIdx);
        _grid.DoDragDrop(data, DragDropEffects.Move);
        ClearDragIndicator();
    }

    private void OnGridDragEnter(object? sender, DragEventArgs e)
    {
        if (_isConverting)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        if (e.Data?.GetDataPresent(RowDragFormat) == true)
            e.Effect = DragDropEffects.Move;
        else if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
        else
            e.Effect = DragDropEffects.None;
    }

    private void OnGridDragOver(object? sender, DragEventArgs e)
    {
        if (_isConverting)
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        if (e.Data?.GetDataPresent(RowDragFormat) == true)
        {
            e.Effect = DragDropEffects.Move;
            Point pt = _grid.PointToClient(new Point(e.X, e.Y));

            // Auto-scroll when dragging near top or bottom edge
            if (pt.Y < _grid.ColumnHeadersHeight + 18 && _grid.FirstDisplayedScrollingRowIndex > 0)
                _grid.FirstDisplayedScrollingRowIndex--;
            else if (pt.Y > _grid.ClientSize.Height - 18 && _grid.FirstDisplayedScrollingRowIndex < _grid.Rows.Count - 1)
                _grid.FirstDisplayedScrollingRowIndex++;

            int nextInsert = ComputeDropInsertIndex(pt);
            if (nextInsert != _dragInsertIndex)
            {
                _dragInsertIndex = nextInsert;
                _grid.Invalidate();
            }
            return;
        }

        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
        else
            e.Effect = DragDropEffects.None;
    }

    private void OnGridDragDrop(object? sender, DragEventArgs e)
    {
        if (_isConverting) return;

        if (e.Data?.GetDataPresent(RowDragFormat) == true)
        {
            int fromIndex = (int)e.Data.GetData(RowDragFormat)!;
            Point pt = _grid.PointToClient(new Point(e.X, e.Y));
            int insertIndex = ComputeDropInsertIndex(pt);
            ClearDragIndicator();

            if (fromIndex < 0 || fromIndex >= _items.Count) return;

            int toIndex = insertIndex > fromIndex ? insertIndex - 1 : insertIndex;
            toIndex = Math.Clamp(toIndex, 0, _items.Count - 1);
            if (toIndex != fromIndex)
                ReorderRow(fromIndex, toIndex);
            return;
        }

        OnDragDropHandler(sender, e);
    }

    private int ComputeDropInsertIndex(Point clientPoint)
    {
        if (_grid.Rows.Count == 0) return 0;

        DataGridView.HitTestInfo hit = _grid.HitTest(clientPoint.X, clientPoint.Y);
        if (hit.RowIndex >= 0)
        {
            Rectangle rowRect = _grid.GetRowDisplayRectangle(hit.RowIndex, false);
            return clientPoint.Y < rowRect.Top + rowRect.Height / 2
                ? hit.RowIndex
                : hit.RowIndex + 1;
        }

        return clientPoint.Y < _grid.ColumnHeadersHeight ? 0 : _grid.Rows.Count;
    }

    private void ClearDragIndicator()
    {
        _dragRowIndex = -1;
        if (_dragInsertIndex != -1)
        {
            _dragInsertIndex = -1;
            _grid.Invalidate();
        }
    }

    private void OnGridPaint(object? sender, PaintEventArgs e)
    {
        if (_dragInsertIndex < 0 || _grid.Rows.Count == 0) return;

        int y;
        if (_dragInsertIndex < _grid.Rows.Count)
        {
            Rectangle rect = _grid.GetRowDisplayRectangle(_dragInsertIndex, false);
            if (rect.Height == 0) return;
            y = rect.Top;
        }
        else
        {
            Rectangle rect = _grid.GetRowDisplayRectangle(_grid.Rows.Count - 1, false);
            if (rect.Height == 0) return;
            y = rect.Bottom - 2;
        }

        if (y < _grid.ColumnHeadersHeight) return;

        var oldSmoothing = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Color.FromArgb(37, 99, 235), 3f);
        using var brush = new SolidBrush(Color.FromArgb(37, 99, 235));
        e.Graphics.DrawLine(pen, 6, y, _grid.ClientSize.Width - 6, y);
        e.Graphics.FillEllipse(brush, 3, y - 4, 8, 8);
        e.Graphics.SmoothingMode = oldSmoothing;
    }

    private void ReorderRow(int fromIndex, int toIndex)
    {
        FileItem item = _items[fromIndex];
        _items.RemoveAt(fromIndex);
        _items.Insert(toIndex, item);

        DataGridViewRow row = _grid.Rows[fromIndex];
        _grid.Rows.RemoveAt(fromIndex);
        _grid.Rows.Insert(toIndex, row);

        _grid.ClearSelection();
        _grid.Rows[toIndex].Selected = true;
        _grid.CurrentCell = _grid.Rows[toIndex].Cells[ColFileName];
        RefreshOutputNamePreviews();
    }

    private void OnAddFiles()
    {
        if (_isConverting) return;
        using var dlg = new OpenFileDialog
        {
            Title = "변환할 이미지, 사운드, PDF 또는 HWPX 파일 선택 (다중 선택 가능)",
            Multiselect = true,
            Filter =
                "지원 파일 (이미지 · 사운드 · PDF · 문서)|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.ico;*.heic;*.avif;*.tga;*.pdf;*.hwpx;*.hwp;*.docx;*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma;*.opus;*.aiff;*.aif|" +
                "이미지 파일|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.ico;*.heic;*.avif;*.tga;*.psd|" +
                "문서 파일 (PDF · HWPX · HWP · DOCX)|*.pdf;*.hwpx;*.hwp;*.docx|" +
                "PDF 파일|*.pdf|" +
                "한글 / Word 문서|*.hwpx;*.hwp;*.docx|" +
                "사운드 파일|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma;*.opus;*.aiff;*.aif;*.amr;*.ac3|" +
                "모든 파일 (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == DialogResult.OK)
            AddPaths(dlg.FileNames);
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var expanded = new List<string>();
        foreach (string p in paths)
        {
            if (Directory.Exists(p))
            {
                try
                {
                    expanded.AddRange(Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories));
                }
                catch { }
            }
            else if (File.Exists(p))
            {
                expanded.Add(p);
            }
        }

        int added = 0;
        int unsupported = 0;

        foreach (string filePath in expanded)
        {
            if (_items.Any(i => string.Equals(i.FullPath, filePath, StringComparison.OrdinalIgnoreCase)))
                continue;

            FileItem? item = MediaDetector.InspectFile(filePath);
            if (item is null)
            {
                unsupported++;
                continue;
            }

            _items.Add(item);
            AddGridRow(item);
            added++;
        }

        UpdateUiState();

        if (added == 0 && unsupported > 0)
        {
            MessageBox.Show(
                this,
                "지원하지 않는 파일 형식입니다.\n이미지(PNG, JPG, WEBP 등), PDF, HWPX, 또는 사운드(MP3, WAV, FLAC 등) 파일을 선택해 주세요.",
                "알림",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private void AddGridRow(FileItem item)
    {
        int rowIdx = _grid.Rows.Add();
        DataGridViewRow row = _grid.Rows[rowIdx];
        row.Tag = item;

        row.Cells[ColType].Value = item.MediaType switch
        {
            MediaType.Image => "이미지",
            MediaType.Audio => "사운드",
            MediaType.Pdf => "PDF",
            MediaType.Document => "문서",
            _ => "기타"
        };
        row.Cells[ColFileName].Value = item.FileName;
        row.Cells[ColFileName].ToolTipText = item.FullPath;
        row.Cells[ColOutputName].Value = BuildPreviewFileName(item, GetCurrentRenameOptions(), rowIdx);
        row.Cells[ColOriginal].Value = $"{item.SourceExtension} · {MediaDetector.FormatFileSize(item.FileSizeBytes)}";

        var comboCell = (DataGridViewComboBoxCell)row.Cells[ColTargetFormat];
        comboCell.Items.Clear();
        comboCell.Items.AddRange(FormatCatalog.GetOutputFormats(item.MediaType));
        comboCell.Value = item.TargetFormat;

        row.Cells[ColStatus].Value = item.StatusMessage;
    }

    private void OnGridCellClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (_isConverting || e.RowIndex < 0) return;

        if (e.ColumnIndex == ColTargetFormat)
        {
            _grid.CurrentCell = _grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            _grid.BeginEdit(true);
            if (_grid.EditingControl is ComboBox cb)
                cb.DroppedDown = true;
        }
    }

    private void OnGridCellContentClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (_isConverting || e.RowIndex < 0) return;

        if (e.ColumnIndex == ColRemove)
        {
            if (_grid.Rows[e.RowIndex].Tag is FileItem item)
                _items.Remove(item);
            _grid.Rows.RemoveAt(e.RowIndex);
            RefreshOutputNamePreviews();
            UpdateUiState();
        }
    }

    private void OnGridCellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex != ColTargetFormat) return;
        DataGridViewRow row = _grid.Rows[e.RowIndex];
        if (row.Tag is FileItem item && row.Cells[ColTargetFormat].Value is string fmt)
        {
            item.TargetFormat = fmt;
            if (item.Status != ConversionStatus.Converting)
            {
                item.Status = ConversionStatus.Pending;
                item.StatusMessage = "대기";
                row.Cells[ColStatus].Value = item.StatusMessage;
            }
            RefreshOutputNamePreviews();
        }
    }

    private void OnGridCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0) return;
        if (_grid.Rows[e.RowIndex].Tag is not FileItem item) return;

        if (e.ColumnIndex == ColType && e.Graphics is Graphics g)
        {
            e.PaintBackground(e.CellBounds, true);

            (Color bg, Color fg, string label) = item.MediaType switch
            {
                MediaType.Image => (Color.FromArgb(219, 234, 254), Color.FromArgb(29, 78, 216), "이미지"),
                MediaType.Audio => (Color.FromArgb(243, 232, 255), Color.FromArgb(126, 34, 206), "사운드"),
                MediaType.Pdf => (Color.FromArgb(254, 226, 226), Color.FromArgb(185, 28, 28), "PDF"),
                MediaType.Document => (Color.FromArgb(209, 250, 229), Color.FromArgb(4, 120, 87), "문서"),
                _ => (Color.FromArgb(226, 232, 240), Color.FromArgb(71, 85, 105), "기타")
            };

            using var boldFont = new Font(Font, FontStyle.Bold);
            Size badgeTextSize = TextRenderer.MeasureText(
                label,
                boldFont,
                Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int pillW = Math.Max(ModernTheme.Scale(_grid, 56), badgeTextSize.Width + ModernTheme.Scale(_grid, 16));
            int pillH = Math.Max(ModernTheme.Scale(_grid, 22), badgeTextSize.Height + ModernTheme.Scale(_grid, 6));
            int pillRadius = Math.Min(pillH / 2, ModernTheme.Scale(_grid, 10));
            var rect = new Rectangle(
                e.CellBounds.X + (e.CellBounds.Width - pillW) / 2,
                e.CellBounds.Y + (e.CellBounds.Height - pillH) / 2,
                pillW,
                pillH);

            var oldSmoothing = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = CreateRoundedRect(rect, pillRadius))
            using (var brush = new SolidBrush(bg))
            {
                g.FillPath(brush, path);
            }
            g.SmoothingMode = oldSmoothing;

            TextRenderer.DrawText(
                g,
                label,
                boldFont,
                rect,
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            e.Handled = true;
            return;
        }

        if (e.ColumnIndex == ColStatus)
        {
            Color color = item.Status switch
            {
                ConversionStatus.Converting => Color.FromArgb(37, 99, 235),
                ConversionStatus.Done => Color.FromArgb(22, 163, 74),
                ConversionStatus.Failed => Color.FromArgb(220, 38, 38),
                _ => Color.FromArgb(100, 116, 139)
            };
            e.CellStyle!.ForeColor = color;
            e.CellStyle!.SelectionForeColor = color;
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void ApplyBatchFormat(MediaType type, string format)
    {
        for (int i = 0; i < _grid.Rows.Count; i++)
        {
            if (_grid.Rows[i].Tag is FileItem item && item.MediaType == type)
            {
                item.TargetFormat = format;
                if (item.Status != ConversionStatus.Converting)
                {
                    item.Status = ConversionStatus.Pending;
                    item.StatusMessage = "대기";
                    _grid.Rows[i].Cells[ColStatus].Value = item.StatusMessage;
                }
                _grid.Rows[i].Cells[ColTargetFormat].Value = format;
            }
        }
        RefreshOutputNamePreviews();
    }

    private BatchRenameOptions GetCurrentRenameOptions() =>
        new(_txtRenameFind.Text, _txtRenameReplace.Text, _txtRenameAppend.Text);

    private void OnResetRename()
    {
        if (_isConverting) return;
        _txtRenameFind.Clear();
        _txtRenameReplace.Clear();
        _txtRenameAppend.Clear();
        RefreshOutputNamePreviews();
    }

    private static string BuildPreviewFileName(FileItem item, BatchRenameOptions opts, int rowIndex)
    {
        if (item.MediaType == MediaType.Pdf)
        {
            string ext = string.IsNullOrWhiteSpace(item.TargetFormat) ? "jpg" : item.TargetFormat.Trim().ToLowerInvariant();
            string stem = Path.GetFileNameWithoutExtension(item.FileName);
            if (FileNameTransformer.HasNumberTag(opts.AppendPattern))
            {
                string first = FileNameTransformer.TransformStem(stem, opts, 0);
                return $"{first}.{ext} ... (페이지별)";
            }

            string baseStem = FileNameTransformer.TransformStem(stem, opts, rowIndex);
            return $"{baseStem}_01.{ext} ... (페이지별)";
        }

        return FileNameTransformer.TransformFileName(item.FileName, item.TargetFormat, opts, rowIndex);
    }

    private void RefreshOutputNamePreviews()
    {
        BatchRenameOptions opts = GetCurrentRenameOptions();
        for (int i = 0; i < _grid.Rows.Count; i++)
        {
            if (_grid.Rows[i].Tag is FileItem item)
            {
                string preview = BuildPreviewFileName(item, opts, i);
                _grid.Rows[i].Cells[ColOutputName].Value = preview;
                _grid.Rows[i].Cells[ColOutputName].ToolTipText = preview;
            }
        }
    }

    private void MoveSelectedRow(int delta)
    {
        if (_isConverting || _grid.CurrentRow is null) return;
        int oldIdx = _grid.CurrentRow.Index;
        int newIdx = oldIdx + delta;
        if (newIdx < 0 || newIdx >= _items.Count) return;

        ReorderRow(oldIdx, newIdx);
    }

    private async Task OnMergeImagesToPdfAsync()
    {
        if (_isConverting) return;

        List<FileItem> imageItems = _items.Where(i => i.MediaType == MediaType.Image).ToList();
        if (imageItems.Count == 0)
        {
            MessageBox.Show(this, "PDF로 병합할 이미지 파일이 목록에 없습니다.", "알림",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string initialDir = !_chkSameDir.Checked && !string.IsNullOrWhiteSpace(_txtOutDir.Text) && Directory.Exists(_txtOutDir.Text)
            ? _txtOutDir.Text.Trim()
            : (Path.GetDirectoryName(imageItems[0].FullPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

        string firstStem = Path.GetFileNameWithoutExtension(imageItems[0].FileName);
        string suggestedStem = FileNameTransformer.TransformStem(firstStem, GetCurrentRenameOptions(), 0);
        if (string.IsNullOrWhiteSpace(suggestedStem))
            suggestedStem = "merged";

        using var dlg = new SaveFileDialog
        {
            Title = $"이미지 {imageItems.Count}장을 하나의 PDF로 저장",
            Filter = "PDF 파일 (*.pdf)|*.pdf",
            DefaultExt = "pdf",
            InitialDirectory = initialDir,
            FileName = $"{suggestedStem}.pdf",
            OverwritePrompt = true
        };

        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        _cts = new CancellationTokenSource();
        SetConvertingState(true);
        _progressBar.Maximum = imageItems.Count;
        _progressBar.Value = 0;

        var progress = new Progress<(int Current, int Total, string FileName)>(p =>
        {
            _progressBar.Value = Math.Min(p.Current, _progressBar.Maximum);
            _lblStatus.Text = $"PDF 병합 중... ({p.Current} / {p.Total}) · {p.FileName}";
        });

        List<string> paths = imageItems.Select(i => i.FullPath).ToList();
        ConversionResult result = await PdfService.CreatePdfFromImagesAsync(paths, dlg.FileName, progress, _cts.Token);

        bool cancelled = _cts.IsCancellationRequested;
        _cts.Dispose();
        _cts = null;
        SetConvertingState(false);

        if (result.Success && !string.IsNullOrEmpty(result.OutputPath))
        {
            _lastOutputDir = Path.GetDirectoryName(result.OutputPath);
            _lblStatus.Text = $"PDF 병합 완료 · {result.OutputCount}장 → {Path.GetFileName(result.OutputPath)}";
        }
        else
        {
            _lblStatus.Text = cancelled
                ? "PDF 병합 중단됨"
                : $"PDF 병합 실패 · {result.ErrorMessage}";
            if (!cancelled)
            {
                MessageBox.Show(this, $"PDF 병합 중 오류가 발생했습니다:\n{result.ErrorMessage}", "오류",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    private void OnOpenAudioEditor()
    {
        if (_isConverting) return;
        var initialAudio = _items
            .Where(i => i.MediaType == MediaType.Audio && File.Exists(i.FullPath))
            .Select(i => i.FullPath)
            .ToList();
        using var dlg = new AudioEditorForm(initialAudio);
        dlg.ShowDialog(this);
    }

    private void OnOpenFileTimeDialog()
    {
        if (_isConverting) return;
        using var dlg = new FileTimeAttributesForm(_items.Select(i => i.FullPath));
        dlg.ShowDialog(this);
    }

    private void OnClearDone()
    {
        if (_isConverting) return;
        for (int i = _grid.Rows.Count - 1; i >= 0; i--)
        {
            if (_grid.Rows[i].Tag is FileItem item && item.Status == ConversionStatus.Done)
            {
                _items.Remove(item);
                _grid.Rows.RemoveAt(i);
            }
        }
        RefreshOutputNamePreviews();
        UpdateUiState();
    }

    private void OnClearAll()
    {
        if (_isConverting) return;
        _items.Clear();
        _grid.Rows.Clear();
        _progressBar.Value = 0;
        UpdateUiState();
    }

    private void OnBrowseOutputDir()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "변환된 파일을 저장할 폴더를 선택하세요",
            UseDescriptionForTitle = true
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            _txtOutDir.Text = dlg.SelectedPath;
    }

    private void OnOpenOutputDir()
    {
        string? dir = !_chkSameDir.Checked && !string.IsNullOrWhiteSpace(_txtOutDir.Text)
            ? _txtOutDir.Text
            : _lastOutputDir;

        if (string.IsNullOrWhiteSpace(dir) && _items.Count > 0)
            dir = Path.GetDirectoryName(_items[0].FullPath);

        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
    }

    private async Task OnConvertOrCancelAsync()
    {
        if (_isConverting)
        {
            _cts?.Cancel();
            _btnConvert.Enabled = false;
            _lblStatus.Text = "변환 중단 중...";
            return;
        }

        if (_items.Count == 0) return;

        // Commit any active combo edit before starting
        _grid.EndEdit();

        string? customOutDir = null;
        if (!_chkSameDir.Checked)
        {
            customOutDir = _txtOutDir.Text.Trim();
            if (string.IsNullOrWhiteSpace(customOutDir))
            {
                MessageBox.Show(this, "출력 폴더를 선택하거나 '원본 폴더에 저장'을 체크해 주세요.", "알림",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        BatchRenameOptions renameOptions = GetCurrentRenameOptions();

        _cts = new CancellationTokenSource();
        SetConvertingState(true);

        int total = _items.Count;
        int success = 0;
        int fail = 0;

        _progressBar.Maximum = total;
        _progressBar.Value = 0;

        for (int i = 0; i < total; i++)
        {
            if (_cts.IsCancellationRequested) break;

            FileItem item = _items[i];
            DataGridViewRow row = _grid.Rows[i];

            item.Status = ConversionStatus.Converting;
            item.StatusMessage = "변환 중...";
            row.Cells[ColStatus].Value = item.StatusMessage;
            _lblStatus.Text = $"변환 진행 중... ({i + 1} / {total}) · {item.FileName}";

            ConversionResult result = await MediaConverter.ConvertAsync(item, customOutDir, _cts.Token, renameOptions, i);

            if (result.Success)
            {
                success++;
                item.Status = ConversionStatus.Done;
                item.StatusMessage = item.MediaType == MediaType.Pdf
                    ? $"완료 → {item.TargetFormat} ({result.OutputCount}장)"
                    : $"완료 → {item.TargetFormat}";
                item.OutputPath = result.OutputPath;
                if (!string.IsNullOrEmpty(result.OutputPath))
                {
                    _lastOutputDir = Path.GetDirectoryName(result.OutputPath);
                    row.Cells[ColOutputName].Value = item.MediaType == MediaType.Pdf
                        ? $"{Path.GetFileName(result.OutputPath)} 외 {Math.Max(0, result.OutputCount - 1)}장"
                        : Path.GetFileName(result.OutputPath);
                }
            }
            else
            {
                fail++;
                item.Status = ConversionStatus.Failed;
                item.StatusMessage = $"실패: {result.ErrorMessage}";
            }

            row.Cells[ColStatus].Value = item.StatusMessage;
            row.Cells[ColStatus].ToolTipText = result.Success ? result.OutputPath : result.ErrorMessage;
            _progressBar.Value = i + 1;
        }

        bool cancelled = _cts.IsCancellationRequested;
        _cts.Dispose();
        _cts = null;

        SetConvertingState(false);

        _lblStatus.Text = cancelled
            ? $"변환 중단됨 · 성공 {success}개, 실패 {fail}개"
            : $"일괄 변환 완료 · 성공 {success}개" + (fail > 0 ? $", 실패 {fail}개" : "");
    }

    private void SetConvertingState(bool converting)
    {
        _isConverting = converting;
        int imgCount = _items.Count(i => i.MediaType == MediaType.Image);
        _btnAddFiles.Enabled = !converting;
        _btnMergePdf.Enabled = !converting && imgCount > 0;
        _btnAudioEditor.Enabled = !converting;
        _btnFileTime.Enabled = !converting;
        _btnMoveUp.Enabled = !converting && _items.Count > 1;
        _btnMoveDown.Enabled = !converting && _items.Count > 1;
        _btnClearDone.Enabled = !converting && _items.Count > 0;
        _btnClearAll.Enabled = !converting && _items.Count > 0;
        _comboBatchImage.Enabled = !converting;
        _comboBatchAudio.Enabled = !converting;
        _txtRenameFind.Enabled = !converting;
        _txtRenameReplace.Enabled = !converting;
        _txtRenameAppend.Enabled = !converting;
        _btnResetRename.Enabled = !converting;
        _chkSameDir.Enabled = !converting;
        _grid.Columns[ColTargetFormat].ReadOnly = converting;
        UpdateOutputDirControls();

        _btnConvert.Text = converting ? "변환 중단" : "일괄 변환 시작";
        _btnConvert.BackColor = converting ? Color.FromArgb(220, 38, 38) : Color.FromArgb(37, 99, 235);
        _btnConvert.Enabled = converting || _items.Count > 0;
    }

    private void UpdateOutputDirControls()
    {
        bool custom = !_chkSameDir.Checked && !_isConverting;
        _txtOutDir.Enabled = custom;
        _btnBrowseOut.Enabled = custom;
    }

    private void UpdateUiState()
    {
        _emptyOverlay.Visible = _items.Count == 0;
        UpdateOutputDirControls();

        int imgCount = _items.Count(i => i.MediaType == MediaType.Image);
        int audCount = _items.Count(i => i.MediaType == MediaType.Audio);
        int pdfCount = _items.Count(i => i.MediaType == MediaType.Pdf);
        int docCount = _items.Count(i => i.MediaType == MediaType.Document);

        string engineInfo = _hasFfmpeg
            ? "엔진: 네이티브 GDI+ · Windows PDF · HwpLib · FFmpeg"
            : "엔진: 네이티브 GDI+ · Windows PDF · HwpLib (사운드/WEBP는 FFmpeg 필요)";
        _lblStatus.Text = _items.Count == 0
            ? $"변환할 파일을 추가하세요  ·  {engineInfo}"
            : $"총 {_items.Count}개 (이미지 {imgCount}, 사운드 {audCount}, PDF {pdfCount}, 문서 {docCount})  ·  {engineInfo}";

        if (!_isConverting)
        {
            _btnConvert.Enabled = _items.Count > 0;
            _btnMergePdf.Enabled = imgCount > 0;
            _btnMoveUp.Enabled = _items.Count > 1;
            _btnMoveDown.Enabled = _items.Count > 1;
            _btnClearAll.Enabled = _items.Count > 0;
            _btnClearDone.Enabled = _items.Count > 0;
        }
    }
}
