using System.Reflection;
using System.Text.Json;
using MultiConverter.Models;
using MultiConverter.Services;
using MultiConverter.UI;

namespace MultiConverter;

public sealed class AudioEditorForm : Form
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".m4v", ".flv", ".mpg", ".mpeg", ".ts"
    };

    private AudioProject _project = new();
    private string? _projectFilePath;
    private bool _isDirty;
    private bool _previewDirty = true;
    private bool _isUpdatingControls;
    private bool _isPlaying;
    private bool _isPaused;
    private bool _isRenderingPreview;
    private string? _previewWavPath;
    private double _playStartTime;
    private DateTime _playWallClockStart;

    private readonly SimpleAudioPlayer _player = new();
    private readonly System.Windows.Forms.Timer _playTimer = new() { Interval = 50 };
    private readonly System.Windows.Forms.Timer _liveRefreshTimer = new() { Interval = 220 };
    private bool _isLiveRefreshing;
    private bool _liveRefreshPending;
    private CancellationTokenSource? _videoCts;
    private CancellationTokenSource? _frameSeekCts;
    private CancellationTokenSource? _bounceCts;

    private const int MaxUndoSteps = 3;
    private readonly List<string> _undoStack = [];
    private readonly Dictionary<Guid, float[]> _waveformCache = [];
    private string? _copiedTrackJson;
    private float[]? _copiedTrackPeaks;
    private bool _isInspectorExpanded;

    // Top toolbar
    private readonly Button _btnAddTrack = new ModernButton();
    private readonly Button _btnAddEmptyTrack = new ModernButton();
    private readonly Button _btnLoadVideo = new ModernButton();
    private readonly Button _btnInsertSilence = new ModernButton();
    private readonly Button _btnSplitTrack = new ModernButton();
    private readonly Button _btnOpenProject = new ModernButton();
    private readonly Button _btnSaveProject = new ModernButton();
    private readonly Button _btnUndo = new ModernButton();
    private readonly Button _btnJumpStart = new ModernButton();
    private readonly Button _btnPlayPause = new ModernButton();
    private readonly Button _btnStop = new ModernButton();
    private readonly Label _lblTime = new();
    private readonly Button _btnZoomOut = new ModernButton();
    private readonly Button _btnZoomIn = new ModernButton();
    private readonly TrackBar _trkMasterVol = new();
    private readonly Label _lblMasterVol = new();
    private readonly ComboBox _cmbFormat = new();
    private readonly Button _btnBounce = new ModernButton();

    // Center split (Timeline | Video preview)
    private readonly SplitContainer _splitMain = new();
    private readonly AudioTimelineControl _timeline = new();
    private readonly Label _lblVideoName = new();
    private readonly Button _btnRemoveVideo = new ModernButton();
    private readonly PictureBox _picVideo = new();
    private readonly NumericUpDown _numVideoTrimStart = new();
    private readonly Button _btnResetVideoTrim = new ModernButton();

    // Bottom selected track editor (collapsible, collapsed by default)
    private readonly Button _btnToggleInspector = new ModernButton();
    private readonly Panel _grpTrack = new();
    private readonly Label _lblSelectedTrack = new();
    private readonly NumericUpDown _numOffset = new();
    private readonly NumericUpDown _numTrimStart = new();
    private readonly NumericUpDown _numTrimEnd = new();
    private readonly Button _btnResetTrim = new ModernButton();

    private readonly TrackBar _trkVol = new();
    private readonly Label _lblVolVal = new();
    private readonly NumericUpDown _numFadeIn = new();
    private readonly NumericUpDown _numFadeOut = new();

    private readonly ComboBox _cmbEqPreset = new();
    private readonly TrackBar _trkEq1 = new();
    private readonly Label _lblEq1 = new();
    private readonly TrackBar _trkEq2 = new();
    private readonly Label _lblEq2 = new();
    private readonly TrackBar _trkEq3 = new();
    private readonly Label _lblEq3 = new();
    private readonly TrackBar _trkEq4 = new();
    private readonly Label _lblEq4 = new();
    private readonly TrackBar _trkEq5 = new();
    private readonly Label _lblEq5 = new();
    private readonly Button _btnResetEq = new ModernButton();
    private CancellationTokenSource? _thumbCts;

    // Status bar
    private readonly Label _lblStatus = new();
    private readonly ToolTip _toolTip = new();

    public AudioEditorForm(IEnumerable<string>? initialAudioFiles = null)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "오디오 멀티트랙 편집기 - MultiConverter";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1220, 720);
        MinimumSize = new Size(1060, 620);
        BackColor = ModernTheme.DarkCanvas;
        ForeColor = ModernTheme.DarkText;
        Font = new Font("Segoe UI", 9f, FontStyle.Regular);
        KeyPreview = true;
        AllowDrop = true;
        LoadAppIcon();
        ModernTheme.ApplyDarkTitleBar(this, true);

        BuildLayout();
        WireEvents();
        ResumeLayout(false);
        PerformLayout();
        WindowBoundsStore.Attach(this, nameof(AudioEditorForm));
        UpdateVideoPanelVisibility();
        UpdateSelectedTrackControls();
        UpdateTitle();

        if (initialAudioFiles is not null)
        {
            var files = initialAudioFiles.Where(File.Exists).ToList();
            if (files.Count > 0)
            {
                Shown += async (_, _) => await AddFilesAsync(files);
            }
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ModernTheme.EnsureControlTextsFit(this);
        PerformLayout();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ModernTheme.EnsureControlTextsFit(this);
        PerformLayout();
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
        catch { }
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12),
            BackColor = ModernTheme.DarkCanvas
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Toolbar
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // Timeline + Video
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Track Inspector
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Status bar

        // --- Row 0: Studio Dark Toolbar Card ---
        var toolbarCard = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            BackColor = ModernTheme.DarkSurface,
            Padding = new Padding(10, 8, 10, 8),
            Margin = new Padding(0, 0, 0, 10)
        };
        var toolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            BackColor = ModernTheme.DarkSurface,
            Margin = Padding.Empty
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var leftFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            BackColor = ModernTheme.DarkSurface,
            Margin = Padding.Empty
        };
        StylePrimaryButton(_btnAddTrack, "+ 트랙 추가", 98);
        StyleSecondaryButton(_btnAddEmptyTrack, "+ 빈 트랙", 84);
        StyleAccentButton(_btnLoadVideo, "🎬 동영상", 94);
        StyleSecondaryButton(_btnInsertSilence, "무음 넣기", 82);
        StyleSecondaryButton(_btnSplitTrack, "자르기", 66);
        StyleSecondaryButton(_btnOpenProject, "열기", 56);
        StyleSecondaryButton(_btnSaveProject, "저장", 56);
        StyleSecondaryButton(_btnUndo, "↩", 34);
        _btnUndo.Enabled = false;
        StyleSecondaryButton(_btnJumpStart, "◀", 34);
        StyleSecondaryButton(_btnPlayPause, "▶ 재생", 82);
        StyleSecondaryButton(_btnStop, "■ 정지", 68);
        _lblTime.Text = "00:00.0 / 00:00.0";
        _lblTime.AutoSize = true;
        _lblTime.Font = new Font("Consolas", 10f, FontStyle.Bold);
        _lblTime.ForeColor = Color.FromArgb(56, 189, 248);
        _lblTime.BackColor = ModernTheme.DarkCanvas;
        _lblTime.Padding = new Padding(8, 4, 8, 4);
        _lblTime.Margin = new Padding(4, 3, 10, 0);
        StyleSecondaryButton(_btnZoomOut, "−", 30);
        _btnZoomOut.Margin = new Padding(0, 0, 4, 0);
        StyleSecondaryButton(_btnZoomIn, "+", 30);

        _toolTip.SetToolTip(_btnAddEmptyTrack, "클립을 드래그해 놓을 수 있는 빈 트랙을 추가합니다");
        _toolTip.SetToolTip(_btnUndo, "실행 취소 (Ctrl+Z, 최대 3단계)");
        _toolTip.SetToolTip(_btnInsertSilence, "지정한 위치에 원하는 시간만큼 무음(Silence)을 삽입합니다");
        _toolTip.SetToolTip(_btnSplitTrack, "선택한 클립을 현재 플레이헤드 위치에서 두 개로 분리합니다 (S)");
        _toolTip.SetToolTip(_btnLoadVideo, "싱크 확인용 참조 동영상을 불러옵니다 (재생 전용)");
        _toolTip.SetToolTip(_btnPlayPause, "재생 / 일시정지 (Space)");
        _toolTip.SetToolTip(_btnZoomOut, "타임라인 축소 (Ctrl + 휠)");
        _toolTip.SetToolTip(_btnZoomIn, "타임라인 확대 (Ctrl + 휠)");

        leftFlow.Controls.AddRange([
            _btnAddTrack, _btnAddEmptyTrack, _btnLoadVideo, _btnInsertSilence, _btnSplitTrack, _btnOpenProject, _btnSaveProject, _btnUndo,
            _btnJumpStart, _btnPlayPause, _btnStop, _lblTime, _btnZoomOut, _btnZoomIn
        ]);

        var rightFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            BackColor = ModernTheme.DarkSurface,
            Margin = Padding.Empty
        };
        var lblMaster = new Label
        {
            Text = "마스터:",
            AutoSize = true,
            ForeColor = ModernTheme.DarkTextSub,
            Margin = new Padding(0, 7, 2, 0)
        };
        _trkMasterVol.Minimum = 0;
        _trkMasterVol.Maximum = 200;
        _trkMasterVol.Value = 100;
        _trkMasterVol.TickStyle = TickStyle.None;
        _trkMasterVol.BackColor = ModernTheme.DarkSurface;
        _trkMasterVol.Width = 78;
        _trkMasterVol.Height = 26;
        _trkMasterVol.Margin = new Padding(0, 3, 2, 0);

        _lblMasterVol.Text = "100%";
        _lblMasterVol.Width = 40;
        _lblMasterVol.TextAlign = ContentAlignment.MiddleLeft;
        _lblMasterVol.ForeColor = ModernTheme.DarkText;
        _lblMasterVol.Margin = new Padding(0, 7, 8, 0);

        _cmbFormat.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbFormat.FlatStyle = FlatStyle.Flat;
        _cmbFormat.BackColor = ModernTheme.DarkElevated;
        _cmbFormat.ForeColor = ModernTheme.DarkText;
        _cmbFormat.Width = 74;
        _cmbFormat.Items.AddRange(FormatCatalog.AudioOutputFormats);
        _cmbFormat.SelectedItem = "MP3";
        _cmbFormat.Margin = new Padding(0, 4, 8, 0);

        StylePrimaryButton(_btnBounce, "바운싱 저장", 106);
        _btnBounce.Margin = Padding.Empty;

        rightFlow.Controls.AddRange([lblMaster, _trkMasterVol, _lblMasterVol, _cmbFormat, _btnBounce]);

        toolbar.Controls.Add(leftFlow, 0, 0);
        toolbar.Controls.Add(rightFlow, 1, 0);
        toolbarCard.Controls.Add(toolbar);

        // --- Row 1: Center Split (Timeline + Reference Video) ---
        _splitMain.Dock = DockStyle.Fill;
        _splitMain.Orientation = Orientation.Vertical;
        _splitMain.SplitterWidth = 8;
        _splitMain.BackColor = ModernTheme.DarkCanvas;
        _splitMain.Panel1MinSize = 0;
        _splitMain.Panel2MinSize = 0;

        var timelineHost = new Panel
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = ModernTheme.DarkCanvas
        };
        _timeline.Dock = DockStyle.Fill;
        _timeline.Project = _project;
        timelineHost.Controls.Add(_timeline);
        _splitMain.Panel1.Controls.Add(timelineHost);

        // Video Preview Panel
        var videoHost = new Panel
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = ModernTheme.DarkSurface,
            Padding = new Padding(10)
        };
        var videoLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = ModernTheme.DarkSurface
        };
        videoLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        videoLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        videoLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var videoHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            BackColor = ModernTheme.DarkSurface,
            Margin = new Padding(0, 0, 0, 8)
        };
        videoHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        videoHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _lblVideoName.Text = "참조 동영상";
        _lblVideoName.Dock = DockStyle.Fill;
        _lblVideoName.ForeColor = ModernTheme.DarkText;
        _lblVideoName.AutoEllipsis = true;
        _lblVideoName.TextAlign = ContentAlignment.MiddleLeft;
        _lblVideoName.Font = new Font("Segoe UI", 9f, FontStyle.Bold);

        ModernTheme.StyleRoundedButton(_btnRemoveVideo, "영상 제거", 74, 26,
            ModernTheme.DarkElevated, ModernTheme.DarkHover, ModernTheme.DarkTextSub, ModernTheme.DarkBorder, 6);

        videoHeader.Controls.Add(_lblVideoName, 0, 0);
        videoHeader.Controls.Add(_btnRemoveVideo, 1, 0);

        _picVideo.Dock = DockStyle.Fill;
        _picVideo.BackColor = Color.Black;
        _picVideo.SizeMode = PictureBoxSizeMode.Zoom;

        var videoTrimBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 8, 0, 0),
            BackColor = ModernTheme.DarkSurface
        };
        videoTrimBar.Controls.Add(new Label
        {
            Text = "앞부분 자르기 (초):",
            AutoSize = true,
            ForeColor = ModernTheme.DarkTextSub,
            Margin = new Padding(0, 5, 6, 0)
        });
        ConfigureDecimalBox(_numVideoTrimStart, 0, 36000, 0.1m, 72);
        _numVideoTrimStart.Margin = new Padding(0, 1, 6, 0);
        ModernTheme.StyleRoundedButton(_btnResetVideoTrim, "복원", 50, 26,
            ModernTheme.DarkElevated, ModernTheme.DarkHover, ModernTheme.DarkText, ModernTheme.DarkBorder, 6);
        _btnResetVideoTrim.Margin = new Padding(0, 1, 0, 0);
        _toolTip.SetToolTip(_numVideoTrimStart, "동영상 앞부분에서 제외할 길이(초)입니다. 타임라인 영상 바의 왼쪽 끝을 드래그하거나 우클릭해도 조절됩니다.");
        videoTrimBar.Controls.Add(_numVideoTrimStart);
        videoTrimBar.Controls.Add(_btnResetVideoTrim);

        videoLayout.Controls.Add(videoHeader, 0, 0);
        videoLayout.Controls.Add(_picVideo, 0, 1);
        videoLayout.Controls.Add(videoTrimBar, 0, 2);
        videoHost.Controls.Add(videoLayout);
        _splitMain.Panel2.Controls.Add(videoHost);

        // --- Row 2: Collapsible Bottom Track Inspector (default: collapsed) ---
        var inspectorHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 8, 0, 4),
            BackColor = ModernTheme.DarkCanvas
        };

        ModernTheme.StyleRoundedButton(_btnToggleInspector, "▸ 선택 트랙 편집 열기", 0, 30,
            ModernTheme.DarkSurface, ModernTheme.DarkElevated, ModernTheme.DarkText, ModernTheme.DarkBorder, 7, bold: true);
        _btnToggleInspector.Dock = DockStyle.Top;
        _btnToggleInspector.TextAlign = ContentAlignment.MiddleLeft;
        _btnToggleInspector.Padding = new Padding(10, 0, 0, 0);

        _grpTrack.Dock = DockStyle.Top;
        _grpTrack.AutoSize = true;
        _grpTrack.Visible = _isInspectorExpanded;
        _grpTrack.BackColor = ModernTheme.DarkSurface;
        _grpTrack.ForeColor = ModernTheme.DarkText;
        _grpTrack.Padding = new Padding(14, 10, 14, 12);
        _grpTrack.Margin = new Padding(0, 4, 0, 0);

        var inspector = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2,
            AutoSize = true,
            BackColor = ModernTheme.DarkSurface,
            Font = new Font("Segoe UI", 9f, FontStyle.Regular)
        };
        inspector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34f));
        inspector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
        inspector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
        inspector.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        inspector.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _lblSelectedTrack.Text = "편집할 트랙을 선택하세요";
        _lblSelectedTrack.AutoSize = true;
        _lblSelectedTrack.ForeColor = ModernTheme.DarkTextSub;
        _lblSelectedTrack.Margin = new Padding(0, 0, 0, 8);
        inspector.SetColumnSpan(_lblSelectedTrack, 3);
        inspector.Controls.Add(_lblSelectedTrack, 0, 0);

        // Section 1: Trim & Offset
        var trimPanel = CreateSectionFlow("구간 편집 (초)");
        ConfigureDecimalBox(_numOffset, 0, 36000, 0.1m, 72);
        ConfigureDecimalBox(_numTrimStart, 0, 36000, 0.1m, 72);
        ConfigureDecimalBox(_numTrimEnd, 0, 36000, 0.1m, 72);
        StyleSecondaryButton(_btnResetTrim, "전체 복원", 74, 26);
        trimPanel.Controls.Add(MakeLabeledRow("시작 위치:", _numOffset));
        trimPanel.Controls.Add(MakeLabeledRow("자르기 시작:", _numTrimStart));
        trimPanel.Controls.Add(MakeLabeledRow("자르기 끝:", _numTrimEnd, _btnResetTrim));

        // Section 2: Volume & Fade
        var volPanel = CreateSectionFlow("볼륨 · 페이드");
        _trkVol.Minimum = 0;
        _trkVol.Maximum = 200;
        _trkVol.Value = 100;
        _trkVol.TickStyle = TickStyle.None;
        _trkVol.BackColor = ModernTheme.DarkSurface;
        _trkVol.Width = 115;
        _trkVol.Height = 26;
        _lblVolVal.Text = "100%";
        _lblVolVal.Width = 42;
        _lblVolVal.ForeColor = ModernTheme.DarkText;
        _lblVolVal.TextAlign = ContentAlignment.MiddleRight;
        ConfigureDecimalBox(_numFadeIn, 0, 600, 0.1m, 72);
        ConfigureDecimalBox(_numFadeOut, 0, 600, 0.1m, 72);
        volPanel.Controls.Add(MakeLabeledRow("볼륨:", _trkVol, _lblVolVal));
        volPanel.Controls.Add(MakeLabeledRow("페이드 인:", _numFadeIn, MakeUnit("초")));
        volPanel.Controls.Add(MakeLabeledRow("페이드 아웃:", _numFadeOut, MakeUnit("초")));

        // Section 3: 5-Band EQ
        var eqPanel = CreateSectionFlow("간단 EQ (5밴드)");
        _cmbEqPreset.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbEqPreset.FlatStyle = FlatStyle.Flat;
        _cmbEqPreset.BackColor = ModernTheme.DarkElevated;
        _cmbEqPreset.ForeColor = ModernTheme.DarkText;
        _cmbEqPreset.Width = 104;
        _cmbEqPreset.Items.AddRange(["기본", "저음 강화", "보컬 강조", "고음 선명", "V자 (신나게)"]);
        _cmbEqPreset.SelectedIndex = 0;
        StyleSecondaryButton(_btnResetEq, "EQ 초기화", 76, 24);
        ConfigureEqTrackBar(_trkEq1);
        ConfigureEqTrackBar(_trkEq2);
        ConfigureEqTrackBar(_trkEq3);
        ConfigureEqTrackBar(_trkEq4);
        ConfigureEqTrackBar(_trkEq5);
        _lblEq1.Text = "0 dB"; _lblEq1.Width = 44; _lblEq1.ForeColor = ModernTheme.DarkText; _lblEq1.TextAlign = ContentAlignment.MiddleRight;
        _lblEq2.Text = "0 dB"; _lblEq2.Width = 44; _lblEq2.ForeColor = ModernTheme.DarkText; _lblEq2.TextAlign = ContentAlignment.MiddleRight;
        _lblEq3.Text = "0 dB"; _lblEq3.Width = 44; _lblEq3.ForeColor = ModernTheme.DarkText; _lblEq3.TextAlign = ContentAlignment.MiddleRight;
        _lblEq4.Text = "0 dB"; _lblEq4.Width = 44; _lblEq4.ForeColor = ModernTheme.DarkText; _lblEq4.TextAlign = ContentAlignment.MiddleRight;
        _lblEq5.Text = "0 dB"; _lblEq5.Width = 44; _lblEq5.ForeColor = ModernTheme.DarkText; _lblEq5.TextAlign = ContentAlignment.MiddleRight;

        eqPanel.Controls.Add(MakeLabeledRow("프리셋:", _cmbEqPreset, _btnResetEq));
        eqPanel.Controls.Add(MakeLabeledRow("60Hz:", _trkEq1, _lblEq1));
        eqPanel.Controls.Add(MakeLabeledRow("230Hz:", _trkEq2, _lblEq2));
        eqPanel.Controls.Add(MakeLabeledRow("910Hz:", _trkEq3, _lblEq3));
        eqPanel.Controls.Add(MakeLabeledRow("3.6kHz:", _trkEq4, _lblEq4));
        eqPanel.Controls.Add(MakeLabeledRow("14kHz:", _trkEq5, _lblEq5));

        inspector.Controls.Add(trimPanel, 0, 1);
        inspector.Controls.Add(volPanel, 1, 1);
        inspector.Controls.Add(eqPanel, 2, 1);
        _grpTrack.Controls.Add(inspector);
        inspectorHost.Controls.Add(_grpTrack);
        inspectorHost.Controls.Add(_btnToggleInspector);

        // --- Row 3: Status bar ---
        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.Height = 22;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.ForeColor = ModernTheme.DarkTextSub;
        _lblStatus.Text = "Ctrl+휠: 줌 · Ctrl+클립 양끝 드래그: 페이드 인/아웃 · Ctrl+Z: 실행 취소(3회) · 영상 바 우클릭: 자르기 · Space: 재생";

        root.Controls.Add(toolbarCard, 0, 0);
        root.Controls.Add(_splitMain, 0, 1);
        root.Controls.Add(inspectorHost, 0, 2);
        root.Controls.Add(_lblStatus, 0, 3);

        Controls.Add(root);
    }

    private static FlowLayoutPanel CreateSectionFlow(string title)
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            BackColor = ModernTheme.DarkSurface,
            Margin = new Padding(0, 0, 12, 0)
        };
        panel.Controls.Add(new Label
        {
            Text = title,
            AutoSize = true,
            Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
            ForeColor = Color.FromArgb(96, 165, 250),
            Margin = new Padding(0, 0, 0, 5)
        });
        return panel;
    }

    private static FlowLayoutPanel MakeLabeledRow(string labelText, Control ctrl, Control? suffix = null)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            BackColor = ModernTheme.DarkSurface,
            Margin = new Padding(0, 2, 0, 2)
        };
        row.Controls.Add(new Label
        {
            Text = labelText,
            Width = 86,
            Height = 26,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = ModernTheme.DarkTextSub,
            Margin = Padding.Empty
        });
        ctrl.Margin = new Padding(0, 1, 6, 0);
        row.Controls.Add(ctrl);
        if (suffix is not null)
        {
            suffix.Margin = new Padding(0, 2, 0, 0);
            row.Controls.Add(suffix);
        }
        return row;
    }

    private static Label MakeUnit(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = ModernTheme.DarkTextMuted,
        Padding = new Padding(0, 4, 0, 0)
    };

    private static void ConfigureDecimalBox(NumericUpDown num, decimal min, decimal max, decimal inc, int width)
    {
        num.DecimalPlaces = 2;
        num.Minimum = min;
        num.Maximum = max;
        num.Increment = inc;
        num.Width = width;
        num.BackColor = ModernTheme.DarkElevated;
        num.ForeColor = ModernTheme.DarkText;
        num.BorderStyle = BorderStyle.FixedSingle;
    }

    private static void ConfigureEqTrackBar(TrackBar trk)
    {
        trk.Minimum = -12;
        trk.Maximum = 12;
        trk.Value = 0;
        trk.TickStyle = TickStyle.None;
        trk.BackColor = ModernTheme.DarkSurface;
        trk.Width = 115;
        trk.Height = 26;
    }

    private static void StylePrimaryButton(Button btn, string text, int width, int height = 30)
    {
        ModernTheme.StyleRoundedButton(btn, text, width, height,
            ModernTheme.AccentBlue, ModernTheme.AccentBlueHover, Color.White, null, 7, bold: true);
        btn.Margin = new Padding(0, 0, 6, 0);
    }

    private static void StyleAccentButton(Button btn, string text, int width, int height = 30)
    {
        ModernTheme.StyleRoundedButton(btn, text, width, height,
            ModernTheme.AccentViolet, ModernTheme.AccentVioletHover, Color.White, null, 7, bold: true);
        btn.Margin = new Padding(0, 0, 6, 0);
    }

    private static void StyleSecondaryButton(Button btn, string text, int width, int height = 30)
    {
        ModernTheme.StyleRoundedButton(btn, text, width, height,
            ModernTheme.DarkElevated, ModernTheme.DarkHover, ModernTheme.DarkText, ModernTheme.DarkBorder, 7);
        btn.Margin = new Padding(0, 0, 6, 0);
    }

    private void WireEvents()
    {
        _btnAddTrack.Click += async (_, _) => await OnAddTrackDialogAsync();
        _btnAddEmptyTrack.Click += (_, _) =>
        {
            PushUndoSnapshot();
            int laneIdx = _project.AddEmptyLane();
            MarkDirty();
            _timeline.RefreshTimeline();
            _lblStatus.Text = $"새 빈 트랙({laneIdx + 1}번)을 추가했습니다. 파형 클립을 끌어다 놓으세요.";
        };
        _btnLoadVideo.Click += async (_, _) => await OnLoadVideoDialogAsync();
        _btnInsertSilence.Click += (_, _) => ShowInsertSilenceDialog(_timeline.PlayheadSeconds, _timeline.SelectedTrackId);
        _btnSplitTrack.Click += (_, _) => SplitSelectedTrackAt(_timeline.SelectedTrackId, _timeline.PlayheadSeconds);
        _btnRemoveVideo.Click += (_, _) => OnRemoveVideo();
        _btnOpenProject.Click += async (_, _) => await OnOpenProjectAsync();
        _btnSaveProject.Click += (_, _) => OnSaveProject();
        _btnUndo.Click += (_, _) => PerformUndo();
        _btnToggleInspector.Click += (_, _) => ToggleInspector();
        _btnJumpStart.Click += (_, _) => SeekTo(0);
        _btnPlayPause.Click += async (_, _) => await OnPlayPauseAsync();
        _btnStop.Click += (_, _) => StopPlayback();
        _btnZoomOut.Click += (_, _) => _timeline.PixelsPerSecond /= 1.3;
        _btnZoomIn.Click += (_, _) => _timeline.PixelsPerSecond *= 1.3;
        _btnBounce.Click += async (_, _) => await OnBounceAsync();

        _trkMasterVol.ValueChanged += (_, _) =>
        {
            _project.MasterVolume = _trkMasterVol.Value / 100.0;
            _lblMasterVol.Text = $"{_trkMasterVol.Value}%";
            MarkDirty();
        };

        _cmbFormat.SelectedIndexChanged += (_, _) =>
        {
            if (_cmbFormat.SelectedItem is string fmt)
            {
                _project.ExportFormat = fmt;
                _isDirty = true;
                UpdateTitle();
            }
        };

        // Timeline events
        _timeline.SelectedTrackChanged += _ => UpdateSelectedTrackControls();
        _timeline.EditStarting += PushUndoSnapshot;
        _timeline.TrackModified += () =>
        {
            MarkDirty();
            UpdateSelectedTrackControls();
            UpdateTimeLabel();
        };
        _timeline.TrackRemoveRequested += id => RemoveTrack(id);
        _timeline.TrackCopyRequested += id => CopyTrackToClipboard(id);
        _timeline.TrackPasteRequested += sec => PasteTrackFromClipboard(sec);
        _timeline.SilenceInsertRequested += (trackId, sec) => ShowInsertSilenceDialog(sec, trackId);
        _timeline.TrackSplitRequested += (trackId, sec) => SplitSelectedTrackAt(trackId, sec);
        _timeline.VideoRemoveRequested += OnRemoveVideo;
        _timeline.VideoTrimChanged += () =>
        {
            SyncVideoTrimControls();
            SyncVideoTrimToLinkedAudioTrack();
            MarkDirty();
            UpdateSelectedTrackControls();
            UpdateTimeLabel();
            if (!_isPlaying || _isPaused)
                _ = RequestSeekFrameAsync(_timeline.PlayheadSeconds);
        };
        _timeline.PlayheadSeeked += sec => OnPlayheadSeeked(sec);

        _numVideoTrimStart.ValueChanged += (_, _) =>
        {
            if (_isUpdatingControls || !_project.HasReferenceVideo) return;
            _project.ReferenceVideoTrimStartSeconds = Math.Clamp((double)_numVideoTrimStart.Value, 0.0, Math.Max(0.0, _project.ReferenceVideoDuration - 0.1));
            SyncVideoTrimToLinkedAudioTrack();
            _timeline.RefreshTimeline();
            UpdateSelectedTrackControls();
            UpdateTimeLabel();
            MarkDirty();
            if (_isPlaying && !_isPaused)
                StartVideoStream(_timeline.PlayheadSeconds);
            else
                _ = RequestSeekFrameAsync(_timeline.PlayheadSeconds);
        };
        _btnResetVideoTrim.Click += (_, _) =>
        {
            if (!_project.HasReferenceVideo) return;
            PushUndoSnapshot();
            _project.ReferenceVideoTrimEndSeconds = 0.0;
            _numVideoTrimStart.Value = 0;
            SyncVideoTrimToLinkedAudioTrack();
            _timeline.RefreshTimeline();
            UpdateSelectedTrackControls();
            UpdateTimeLabel();
            MarkDirty();
        };

        // Inspector events
        _numOffset.ValueChanged += (_, _) => ApplyInspectorToTrack(t => t.OffsetSeconds = (double)_numOffset.Value);
        _numTrimStart.ValueChanged += (_, _) => ApplyInspectorToTrack(t => t.TrimStartSeconds = (double)_numTrimStart.Value);
        _numTrimEnd.ValueChanged += (_, _) => ApplyInspectorToTrack(t => t.TrimEndSeconds = (double)_numTrimEnd.Value);
        _btnResetTrim.Click += (_, _) =>
        {
            PushUndoSnapshot();
            ApplyInspectorToTrack(t =>
            {
                t.TrimStartSeconds = 0;
                t.TrimEndSeconds = t.SourceDuration;
            });
        };

        _trkVol.ValueChanged += (_, _) =>
        {
            _lblVolVal.Text = $"{_trkVol.Value}%";
            ApplyInspectorToLane(t => t.Volume = _trkVol.Value / 100.0);
        };
        _numFadeIn.ValueChanged += (_, _) => ApplyInspectorToTrack(t => t.FadeInSeconds = (double)_numFadeIn.Value);
        _numFadeOut.ValueChanged += (_, _) => ApplyInspectorToTrack(t => t.FadeOutSeconds = (double)_numFadeOut.Value);

        _cmbEqPreset.SelectedIndexChanged += (_, _) =>
        {
            if (_isUpdatingControls) return;
            (int b1, int b2, int b3, int b4, int b5) = _cmbEqPreset.SelectedIndex switch
            {
                1 => (6, 4, 0, -1, -2),   // 저음 강화
                2 => (-2, 0, 5, 3, 1),    // 보컬 강조
                3 => (-2, -1, 1, 4, 6),   // 고음 선명
                4 => (5, 2, -2, 3, 5),    // V자 (신나게)
                _ => (0, 0, 0, 0, 0)      // 기본
            };
            _isUpdatingControls = true;
            _trkEq1.Value = b1;
            _trkEq2.Value = b2;
            _trkEq3.Value = b3;
            _trkEq4.Value = b4;
            _trkEq5.Value = b5;
            _isUpdatingControls = false;
            ApplyEqFromSliders();
        };

        _trkEq1.ValueChanged += (_, _) => ApplyEqFromSliders();
        _trkEq2.ValueChanged += (_, _) => ApplyEqFromSliders();
        _trkEq3.ValueChanged += (_, _) => ApplyEqFromSliders();
        _trkEq4.ValueChanged += (_, _) => ApplyEqFromSliders();
        _trkEq5.ValueChanged += (_, _) => ApplyEqFromSliders();
        _btnResetEq.Click += (_, _) =>
        {
            PushUndoSnapshot();
            _isUpdatingControls = true;
            _cmbEqPreset.SelectedIndex = 0;
            _trkEq1.Value = 0;
            _trkEq2.Value = 0;
            _trkEq3.Value = 0;
            _trkEq4.Value = 0;
            _trkEq5.Value = 0;
            _isUpdatingControls = false;
            ApplyEqFromSliders();
        };

        // Drag & drop on form & timeline
        DragEnter += OnFileDragEnter;
        DragDrop += async (_, e) => await OnFileDragDropAsync(e);
        _timeline.DragEnter += OnFileDragEnter;
        _timeline.DragDrop += async (_, e) => await OnFileDragDropAsync(e);

        _playTimer.Tick += (_, _) => OnPlayTimerTick();
        _liveRefreshTimer.Tick += async (_, _) =>
        {
            _liveRefreshTimer.Stop();
            await RefreshLivePreviewAsync();
        };

        KeyDown += async (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.Z && ActiveControl is not TextBox)
            {
                e.SuppressKeyPress = true;
                PerformUndo();
                return;
            }
            if (e.Control && e.KeyCode == Keys.C && ActiveControl is not TextBox && ActiveControl is not NumericUpDown)
            {
                if (_timeline.SelectedTrackId is Guid copyId)
                {
                    e.SuppressKeyPress = true;
                    CopyTrackToClipboard(copyId);
                }
                return;
            }
            if (e.Control && e.KeyCode == Keys.V && ActiveControl is not TextBox && ActiveControl is not NumericUpDown)
            {
                e.SuppressKeyPress = true;
                PasteTrackFromClipboard(_timeline.PlayheadSeconds);
                return;
            }
            if (!e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.S && ActiveControl is not TextBox && ActiveControl is not NumericUpDown)
            {
                e.SuppressKeyPress = true;
                SplitSelectedTrackAt(_timeline.SelectedTrackId, _timeline.PlayheadSeconds);
                return;
            }
            if (e.KeyCode == Keys.Space && ActiveControl is not TextBox && ActiveControl is not NumericUpDown)
            {
                e.SuppressKeyPress = true;
                await OnPlayPauseAsync();
            }
        };

        FormClosing += OnFormClosingHandler;
    }

    private void OnFileDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
        else
            e.Effect = DragDropEffects.None;
    }

    private async Task OnFileDragDropAsync(DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            await AddFilesAsync(files);
    }

    private async Task OnAddTrackDialogAsync()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "트랙에 추가할 음악 파일 선택",
            Multiselect = true,
            Filter =
                "사운드 파일|*.mp3;*.wav;*.flac;*.ogg;*.m4a;*.aac;*.wma;*.opus;*.aiff;*.aif|" +
                "모든 파일 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            await AddFilesAsync(dlg.FileNames);
    }

    private async Task OnLoadVideoDialogAsync()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "싱크 확인용 참조 동영상 선택 (재생 전용)",
            Filter =
                "동영상 파일|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.wmv;*.m4v;*.flv;*.mpg;*.mpeg;*.ts|" +
                "모든 파일 (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            await LoadReferenceVideoAsync(dlg.FileName);
    }

    private async Task AddFilesAsync(IEnumerable<string> paths)
    {
        int addedAudio = 0;
        foreach (string path in paths)
        {
            if (!File.Exists(path)) continue;

            string ext = Path.GetExtension(path);
            if (VideoExtensions.Contains(ext))
            {
                await LoadReferenceVideoAsync(path);
                continue;
            }

            if (string.Equals(ext, AudioProjectStore.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                await LoadProjectFromFileAsync(path);
                continue;
            }

            var (type, _) = MediaDetector.Detect(path);
            if (type != MediaType.Audio) continue;

            _lblStatus.Text = $"불러오는 중... {Path.GetFileName(path)}";
            double duration = await AudioEditorService.ProbeDurationAsync(path);
            float[] peaks = await AudioEditorService.ExtractWaveformPeaksAsync(path, 260);

            var track = new AudioTrack
            {
                FilePath = path,
                DisplayName = Path.GetFileName(path),
                SourceDuration = duration > 0 ? duration : 1.0,
                TrimStartSeconds = 0,
                TrimEndSeconds = duration > 0 ? duration : 1.0,
                OffsetSeconds = 0,
                Volume = 1.0,
                LaneIndex = _project.GetLaneCount(),
                WaveformPeaks = peaks
            };
            _project.Tracks.Add(track);
            _timeline.SelectedTrackId = track.Id;
            addedAudio++;
        }

        if (addedAudio > 0)
        {
            MarkDirty();
            _timeline.RefreshTimeline();
            UpdateSelectedTrackControls();
            UpdateTimeLabel();
            _lblStatus.Text = $"{addedAudio}개 트랙 추가됨 · 총 {_project.Tracks.Count}트랙";
        }
    }

    private async Task LoadReferenceVideoAsync(string videoPath)
    {
        StopPlayback();
        _lblStatus.Text = $"동영상 분석 중... {Path.GetFileName(videoPath)}";
        double duration = await AudioEditorService.ProbeDurationAsync(videoPath);

        _project.ReferenceVideoPath = videoPath;
        _project.ReferenceVideoDuration = duration > 0 ? duration : 10.0;
        _project.ReferenceVideoTrimStartSeconds = 0.0;
        _project.ReferenceVideoTrimEndSeconds = 0.0;
        _lblVideoName.Text = Path.GetFileName(videoPath);

        // Remove any previous reference video audio track before linking the new one
        _project.Tracks.RemoveAll(t => t.IsFromReferenceVideo);

        bool hasAudio = await AudioEditorService.HasAudioStreamAsync(videoPath);
        if (hasAudio)
        {
            float[] peaks = await AudioEditorService.ExtractWaveformPeaksAsync(videoPath, 260);
            var videoAudioTrack = new AudioTrack
            {
                FilePath = videoPath,
                DisplayName = $"🎬 {Path.GetFileName(videoPath)} (오디오)",
                SourceDuration = _project.ReferenceVideoDuration,
                TrimStartSeconds = 0,
                TrimEndSeconds = _project.ReferenceVideoDuration,
                OffsetSeconds = 0,
                Volume = 1.0,
                IsFromReferenceVideo = true,
                WaveformPeaks = peaks
            };
            _project.Tracks.Insert(0, videoAudioTrack);
            _timeline.SelectedTrackId = videoAudioTrack.Id;
        }

        SyncVideoTrimControls();
        UpdateVideoPanelVisibility();
        _timeline.RefreshTimeline();
        UpdateSelectedTrackControls();
        UpdateTimeLabel();
        MarkDirty();

        await RequestSeekFrameAsync(_timeline.PlayheadSeconds);
        LoadVideoThumbnailsInBackground(videoPath, _project.ReferenceVideoDuration);
        _lblStatus.Text = hasAudio
            ? $"참조 동영상 + 오디오 트랙 로드 완료 · {Path.GetFileName(videoPath)} ({AudioEditorService.FormatTime(_project.ReferenceVideoDuration)})"
            : $"참조 동영상 로드 완료 (오디오 없음) · {Path.GetFileName(videoPath)} ({AudioEditorService.FormatTime(_project.ReferenceVideoDuration)})";
    }

    private void LoadVideoThumbnailsInBackground(string videoPath, double duration)
    {
        _thumbCts?.Cancel();
        _thumbCts?.Dispose();
        _thumbCts = new CancellationTokenSource();
        CancellationToken token = _thumbCts.Token;

        _ = Task.Run(async () =>
        {
            var thumbs = await VideoPreviewService.ExtractTimelineThumbnailsAsync(videoPath, duration, 32, 44, token);
            if (token.IsCancellationRequested || IsDisposed)
            {
                foreach (var b in thumbs) b.Dispose();
                return;
            }
            try
            {
                BeginInvoke(() =>
                {
                    if (token.IsCancellationRequested || IsDisposed)
                    {
                        foreach (var b in thumbs) b.Dispose();
                        return;
                    }
                    _timeline.SetVideoThumbnails(thumbs);
                });
            }
            catch
            {
                foreach (var b in thumbs) b.Dispose();
            }
        }, token);
    }

    private void SyncVideoTrimToLinkedAudioTrack()
    {
        AudioTrack? linked = _project.Tracks.FirstOrDefault(t => t.IsFromReferenceVideo);
        if (linked is null) return;
        double effectiveEnd = _project.ReferenceVideoEffectiveEnd;
        linked.TrimStartSeconds = Math.Clamp(_project.ReferenceVideoTrimStartSeconds, 0.0, Math.Max(0.0, effectiveEnd - 0.1));
        linked.TrimEndSeconds = Math.Clamp(effectiveEnd, linked.TrimStartSeconds + 0.1, linked.SourceDuration);
        linked.OffsetSeconds = 0.0;
        linked.NormalizeRanges();
    }

    private void OnRemoveVideo()
    {
        _thumbCts?.Cancel();
        StopVideoStream();
        _timeline.ClearVideoThumbnails();
        _project.Tracks.RemoveAll(t => t.IsFromReferenceVideo);
        if (_timeline.SelectedTrackId is Guid sid && !_project.Tracks.Any(t => t.Id == sid))
            _timeline.SelectedTrackId = _project.Tracks.FirstOrDefault()?.Id;
        _project.ReferenceVideoPath = null;
        _project.ReferenceVideoRelativePath = null;
        _project.ReferenceVideoDuration = 0;
        _project.ReferenceVideoTrimStartSeconds = 0;
        _project.ReferenceVideoTrimEndSeconds = 0;
        SyncVideoTrimControls();
        SetPreviewImage(null);
        UpdateVideoPanelVisibility();
        _timeline.RefreshTimeline();
        UpdateSelectedTrackControls();
        UpdateTimeLabel();
        MarkDirty();
        _lblStatus.Text = "참조 동영상을 제거했습니다.";
    }

    private void SyncVideoTrimControls()
    {
        _isUpdatingControls = true;
        decimal maxTrim = (decimal)Math.Max(0.0, _project.ReferenceVideoDuration - 0.1);
        _numVideoTrimStart.Maximum = Math.Max(0.1m, maxTrim);
        _numVideoTrimStart.Value = (decimal)Math.Clamp(_project.ReferenceVideoTrimStartSeconds, 0.0, (double)_numVideoTrimStart.Maximum);
        _numVideoTrimStart.Enabled = _project.HasReferenceVideo;
        _btnResetVideoTrim.Enabled = _project.HasReferenceVideo;
        _isUpdatingControls = false;
    }

    private void UpdateVideoPanelVisibility()
    {
        bool hasVideo = _project.HasReferenceVideo;
        _splitMain.Panel2Collapsed = !hasVideo;
        if (!hasVideo) return;

        int totalW = _splitMain.Width;
        int minP1 = Math.Min(420, Math.Max(0, totalW / 3));
        int minP2 = Math.Min(240, Math.Max(0, totalW / 4));
        int maxDist = totalW - minP2 - _splitMain.SplitterWidth;
        if (totalW <= _splitMain.SplitterWidth || maxDist <= minP1)
            return;

        _splitMain.Panel1MinSize = 0;
        _splitMain.Panel2MinSize = 0;
        int targetPanel2 = Math.Clamp(360, minP2, totalW / 2);
        int desired = Math.Clamp(totalW - targetPanel2 - _splitMain.SplitterWidth, minP1, maxDist);
        _splitMain.SplitterDistance = desired;
        _splitMain.Panel1MinSize = minP1;
        _splitMain.Panel2MinSize = minP2;
    }

    private AudioTrack? GetSelectedTrack() =>
        _timeline.SelectedTrackId is Guid id ? _project.Tracks.FirstOrDefault(t => t.Id == id) : null;

    private void UpdateSelectedTrackControls()
    {
        if (!_isInspectorExpanded) return;

        AudioTrack? track = GetSelectedTrack();
        bool enabled = track is not null && !track.IsMissingFile;

        _isUpdatingControls = true;
        _numOffset.Enabled = enabled;
        _numTrimStart.Enabled = enabled;
        _numTrimEnd.Enabled = enabled;
        _btnResetTrim.Enabled = enabled;
        _trkVol.Enabled = enabled;
        _numFadeIn.Enabled = enabled;
        _numFadeOut.Enabled = enabled;
        _cmbEqPreset.Enabled = enabled;
        _trkEq1.Enabled = enabled;
        _trkEq2.Enabled = enabled;
        _trkEq3.Enabled = enabled;
        _trkEq4.Enabled = enabled;
        _trkEq5.Enabled = enabled;
        _btnResetEq.Enabled = enabled;

        if (track is null)
        {
            _lblSelectedTrack.Text = "편집할 트랙을 선택하세요";
            _numOffset.Value = 0;
            _numTrimStart.Value = 0;
            _numTrimEnd.Value = 0;
            _trkVol.Value = 100;
            _lblVolVal.Text = "100%";
            _numFadeIn.Value = 0;
            _numFadeOut.Value = 0;
            _trkEq1.Value = 0; _lblEq1.Text = "0 dB";
            _trkEq2.Value = 0; _lblEq2.Text = "0 dB";
            _trkEq3.Value = 0; _lblEq3.Text = "0 dB";
            _trkEq4.Value = 0; _lblEq4.Text = "0 dB";
            _trkEq5.Value = 0; _lblEq5.Text = "0 dB";
        }
        else
        {
            track.NormalizeRanges();
            decimal maxDur = (decimal)Math.Max(0.1, track.SourceDuration);
            _lblSelectedTrack.Text =
                $"선택됨: {track.DisplayName}  (원본 {AudioEditorService.FormatTime(track.SourceDuration)} · 편집 길이 {AudioEditorService.FormatTime(track.ClipDuration)})";

            _numOffset.Value = (decimal)Math.Clamp(track.OffsetSeconds, 0, (double)_numOffset.Maximum);
            _numTrimStart.Maximum = maxDur;
            _numTrimEnd.Maximum = maxDur;
            _numTrimStart.Value = (decimal)Math.Clamp(track.TrimStartSeconds, 0, (double)maxDur);
            _numTrimEnd.Value = (decimal)Math.Clamp(track.TrimEndSeconds, 0, (double)maxDur);

            int volPct = (int)Math.Round(track.Volume * 100);
            _trkVol.Value = Math.Clamp(volPct, _trkVol.Minimum, _trkVol.Maximum);
            _lblVolVal.Text = $"{_trkVol.Value}%";

            _numFadeIn.Maximum = maxDur;
            _numFadeOut.Maximum = maxDur;
            _numFadeIn.Value = (decimal)Math.Clamp(track.FadeInSeconds, 0, (double)maxDur);
            _numFadeOut.Value = (decimal)Math.Clamp(track.FadeOutSeconds, 0, (double)maxDur);

            _trkEq1.Value = (int)Math.Round(track.EqBand1Db);
            _trkEq2.Value = (int)Math.Round(track.EqBand2Db);
            _trkEq3.Value = (int)Math.Round(track.EqBand3Db);
            _trkEq4.Value = (int)Math.Round(track.EqBand4Db);
            _trkEq5.Value = (int)Math.Round(track.EqBand5Db);
            _lblEq1.Text = FormatDb(_trkEq1.Value);
            _lblEq2.Text = FormatDb(_trkEq2.Value);
            _lblEq3.Text = FormatDb(_trkEq3.Value);
            _lblEq4.Text = FormatDb(_trkEq4.Value);
            _lblEq5.Text = FormatDb(_trkEq5.Value);
        }

        _isUpdatingControls = false;
    }

    private void ApplyInspectorToTrack(Action<AudioTrack> mutator)
    {
        if (_isUpdatingControls) return;
        AudioTrack? track = GetSelectedTrack();
        if (track is null) return;

        mutator(track);
        track.NormalizeRanges();
        MarkDirty();
        _timeline.RefreshTimeline();
        UpdateTimeLabel();
        _lblSelectedTrack.Text =
            $"선택됨: {track.DisplayName}  (원본 {AudioEditorService.FormatTime(track.SourceDuration)} · 편집 길이 {AudioEditorService.FormatTime(track.ClipDuration)})";
    }

    private void ApplyInspectorToLane(Action<AudioTrack> mutator)
    {
        if (_isUpdatingControls) return;
        AudioTrack? selected = GetSelectedTrack();
        if (selected is null) return;

        foreach (AudioTrack laneTrack in _project.GetTracksInLane(selected.LaneIndex))
        {
            mutator(laneTrack);
            laneTrack.NormalizeRanges();
        }
        MarkDirty();
        _timeline.RefreshTimeline();
        UpdateTimeLabel();
        _lblSelectedTrack.Text =
            $"선택됨: {selected.DisplayName}  (원본 {AudioEditorService.FormatTime(selected.SourceDuration)} · 편집 길이 {AudioEditorService.FormatTime(selected.ClipDuration)})";
    }

    private void ApplyEqFromSliders()
    {
        _lblEq1.Text = FormatDb(_trkEq1.Value);
        _lblEq2.Text = FormatDb(_trkEq2.Value);
        _lblEq3.Text = FormatDb(_trkEq3.Value);
        _lblEq4.Text = FormatDb(_trkEq4.Value);
        _lblEq5.Text = FormatDb(_trkEq5.Value);

        ApplyInspectorToLane(t =>
        {
            t.EqBand1Db = _trkEq1.Value;
            t.EqBand2Db = _trkEq2.Value;
            t.EqBand3Db = _trkEq3.Value;
            t.EqBand4Db = _trkEq4.Value;
            t.EqBand5Db = _trkEq5.Value;
        });

        if (!_isUpdatingControls && _isPlaying && !_isPaused)
            ScheduleLivePreviewRefresh();
    }

    private static string FormatDb(int db) => db > 0 ? $"+{db} dB" : $"{db} dB";

    private void RemoveTrack(Guid id)
    {
        AudioTrack? target = _project.Tracks.FirstOrDefault(t => t.Id == id);
        if (target is null) return;

        PushUndoSnapshot();
        _project.Tracks.Remove(target);
        _project.CompactEmptyLanes();
        if (_timeline.SelectedTrackId == id)
            _timeline.SelectedTrackId = _project.Tracks.FirstOrDefault()?.Id;

        MarkDirty();
        _timeline.RefreshTimeline();
        UpdateSelectedTrackControls();
        UpdateTimeLabel();
    }

    private void ToggleInspector()
    {
        _isInspectorExpanded = !_isInspectorExpanded;
        _grpTrack.Visible = _isInspectorExpanded;
        _btnToggleInspector.Text = _isInspectorExpanded
            ? "▾ 선택 트랙 편집 닫기"
            : "▸ 선택 트랙 편집 열기";
        if (_isInspectorExpanded)
            UpdateSelectedTrackControls();
    }

    private void PushUndoSnapshot()
    {
        foreach (AudioTrack t in _project.Tracks)
        {
            if (t.WaveformPeaks.Length > 0)
                _waveformCache[t.Id] = t.WaveformPeaks;
        }

        string snapshot = JsonSerializer.Serialize(_project);
        _undoStack.Add(snapshot);
        while (_undoStack.Count > MaxUndoSteps)
            _undoStack.RemoveAt(0);
        UpdateUndoButtonState();
    }

    private void PerformUndo()
    {
        if (_undoStack.Count == 0) return;
        string json = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);

        try
        {
            AudioProject? restored = JsonSerializer.Deserialize<AudioProject>(json);
            if (restored is null) return;

            foreach (AudioTrack t in restored.Tracks)
            {
                if (t.IsSilence)
                {
                    t.IsMissingFile = false;
                    t.WaveformPeaks = AudioEditorService.CreateSilencePeaks();
                }
                else if (_waveformCache.TryGetValue(t.Id, out float[]? cached))
                    t.WaveformPeaks = cached;
                t.NormalizeRanges();
            }

            _project = restored;
            _project.EnsureLaneIndices();
            _project.CompactEmptyLanes();
            _timeline.Project = _project;
            if (_timeline.SelectedTrackId is Guid sid && !_project.Tracks.Any(t => t.Id == sid))
                _timeline.SelectedTrackId = _project.Tracks.FirstOrDefault()?.Id;

            _isUpdatingControls = true;
            _trkMasterVol.Value = Math.Clamp((int)Math.Round(_project.MasterVolume * 100), _trkMasterVol.Minimum, _trkMasterVol.Maximum);
            _lblMasterVol.Text = $"{_trkMasterVol.Value}%";
            if (_cmbFormat.Items.Contains(_project.ExportFormat))
                _cmbFormat.SelectedItem = _project.ExportFormat;
            _isUpdatingControls = false;

            SyncVideoTrimControls();
            UpdateVideoPanelVisibility();
            _timeline.RefreshTimeline();
            UpdateSelectedTrackControls();
            UpdateTimeLabel();
            MarkDirty();
            UpdateUndoButtonState();
            if (_project.HasReferenceVideo && (!_isPlaying || _isPaused))
                _ = RequestSeekFrameAsync(_timeline.PlayheadSeconds);
            _lblStatus.Text = $"실행 취소됨 (남은 횟수: {_undoStack.Count}/{MaxUndoSteps})";
        }
        catch { }
    }

    private void ShowInsertSilenceDialog(double defaultAtSeconds, Guid? preferredTrackId)
    {
        if (_project.Tracks.Count == 0)
        {
            MessageBox.Show(this, "먼저 오디오 트랙을 추가하세요.", "무음 넣기", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        AudioTrack? targetTrack = preferredTrackId is Guid pid
            ? _project.Tracks.FirstOrDefault(t => t.Id == pid)
            : GetSelectedTrack();

        using var dlg = new Form
        {
            Text = "무음(Silence) 넣기",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            ClientSize = new Size(340, 210),
            BackColor = ModernTheme.DarkSurface,
            ForeColor = ModernTheme.DarkText,
            Font = new Font("Segoe UI", 9f, FontStyle.Regular)
        };
        ModernTheme.ApplyDarkTitleBar(dlg, true);

        var lblAt = new Label
        {
            Text = "삽입 위치 (초):",
            Location = new Point(20, 22),
            AutoSize = true,
            ForeColor = ModernTheme.DarkTextSub
        };
        var numAt = new NumericUpDown
        {
            Location = new Point(150, 18),
            Width = 160,
            DecimalPlaces = 2,
            Increment = 0.5m,
            Minimum = 0m,
            Maximum = 36000m,
            Value = (decimal)Math.Clamp(defaultAtSeconds, 0.0, 36000.0),
            BackColor = ModernTheme.DarkElevated,
            ForeColor = ModernTheme.DarkText
        };

        var lblDur = new Label
        {
            Text = "무음 길이 (초):",
            Location = new Point(20, 58),
            AutoSize = true,
            ForeColor = ModernTheme.DarkTextSub
        };
        var numDur = new NumericUpDown
        {
            Location = new Point(150, 54),
            Width = 160,
            DecimalPlaces = 2,
            Increment = 0.5m,
            Minimum = 0.05m,
            Maximum = 3600m,
            Value = 2.00m,
            BackColor = ModernTheme.DarkElevated,
            ForeColor = ModernTheme.DarkText
        };

        var radSelected = new RadioButton
        {
            Text = targetTrack is not null ? $"선택 트랙만 ({targetTrack.DisplayName})" : "선택 트랙만 (선택 없음)",
            Location = new Point(20, 96),
            Width = 300,
            AutoEllipsis = true,
            ForeColor = ModernTheme.DarkText,
            Enabled = targetTrack is not null,
            Checked = targetTrack is not null
        };
        var radAll = new RadioButton
        {
            Text = "모든 트랙 (전체 뒤로 밀기)",
            Location = new Point(20, 122),
            Width = 300,
            ForeColor = ModernTheme.DarkText,
            Checked = targetTrack is null
        };

        var btnOk = new ModernButton();
        StylePrimaryButton(btnOk, "무음 넣기", 96, 32);
        btnOk.Location = new Point(132, 162);
        btnOk.DialogResult = DialogResult.OK;

        var btnCancel = new ModernButton();
        StyleSecondaryButton(btnCancel, "취소", 74, 32);
        btnCancel.Location = new Point(236, 162);
        btnCancel.DialogResult = DialogResult.Cancel;

        dlg.Controls.AddRange([lblAt, numAt, lblDur, numDur, radSelected, radAll, btnOk, btnCancel]);
        dlg.AcceptButton = btnOk;
        dlg.CancelButton = btnCancel;

        if (dlg.ShowDialog(this) != DialogResult.OK)
            return;

        double atSec = (double)numAt.Value;
        double silenceSec = (double)numDur.Value;
        Guid? onlyId = radSelected.Checked && targetTrack is not null ? targetTrack.Id : null;

        PushUndoSnapshot();
        var (shifted, split, created) = AudioEditorService.InsertSilence(_project, atSec, silenceSec, onlyId);
        foreach (AudioTrack t in created)
        {
            if (t.WaveformPeaks.Length > 0)
                _waveformCache[t.Id] = t.WaveformPeaks;
        }

        _timeline.RefreshTimeline();
        if (created.Count > 0)
            _timeline.SelectedTrackId = created[0].Id;
        UpdateSelectedTrackControls();
        UpdateTimeLabel();
        MarkDirty();
        _lblStatus.Text =
            $"{AudioEditorService.FormatTime(atSec)} 위치에 무음 {silenceSec:0.##}초 삽입 완료 (이동 {shifted} · 분할 {split})";
    }

    private void SplitSelectedTrackAt(Guid? trackId, double atSeconds)
    {
        if (trackId is not Guid id)
        {
            _lblStatus.Text = "먼저 자를(분리할) 파형 클립을 선택하세요.";
            return;
        }

        AudioTrack? target = _project.Tracks.FirstOrDefault(t => t.Id == id);
        if (target is null) return;

        if (atSeconds <= target.OffsetSeconds + 0.05 || atSeconds >= target.TimelineEnd - 0.05)
        {
            _lblStatus.Text = $"플레이헤드({AudioEditorService.FormatTime(atSeconds)})가 선택된 클립 범위 안에 있어야 합니다.";
            return;
        }

        PushUndoSnapshot();
        AudioTrack? secondPart = AudioEditorService.SplitTrackAt(_project, id, atSeconds);
        if (secondPart is null) return;

        if (secondPart.WaveformPeaks.Length > 0)
            _waveformCache[secondPart.Id] = secondPart.WaveformPeaks;

        _timeline.SelectedTrackId = secondPart.Id;
        _timeline.RefreshTimeline();
        UpdateSelectedTrackControls();
        UpdateTimeLabel();
        MarkDirty();
        _lblStatus.Text = $"{AudioEditorService.FormatTime(atSeconds)} 위치에서 클립을 두 개로 분리했습니다 ({target.DisplayName})";
    }

    private void CopyTrackToClipboard(Guid trackId)
    {
        AudioTrack? track = _project.Tracks.FirstOrDefault(t => t.Id == trackId);
        if (track is null) return;

        _copiedTrackJson = JsonSerializer.Serialize(track);
        _copiedTrackPeaks = track.WaveformPeaks.Length > 0 ? track.WaveformPeaks : null;
        _lblStatus.Text = $"복사됨: {track.DisplayName} (Ctrl+V로 현재 플레이헤드 위치에 붙여넣기)";
    }

    private void PasteTrackFromClipboard(double atSeconds)
    {
        if (string.IsNullOrEmpty(_copiedTrackJson))
        {
            _lblStatus.Text = "복사된 파형이 없습니다. 먼저 트랙을 선택하고 Ctrl+C를 누르세요.";
            return;
        }

        AudioTrack? clone = JsonSerializer.Deserialize<AudioTrack>(_copiedTrackJson);
        if (clone is null) return;

        PushUndoSnapshot();
        clone.Id = Guid.NewGuid();
        clone.OffsetSeconds = Math.Max(0.0, atSeconds);
        clone.WaveformPeaks = clone.IsSilence
            ? AudioEditorService.CreateSilencePeaks()
            : (_copiedTrackPeaks ?? []);
        clone.IsMissingFile = !clone.IsSilence && (string.IsNullOrWhiteSpace(clone.FilePath) || !File.Exists(clone.FilePath));
        clone.NormalizeRanges();

        if (clone.WaveformPeaks.Length > 0)
            _waveformCache[clone.Id] = clone.WaveformPeaks;

        int selIdx = _timeline.SelectedTrackId is Guid sid
            ? _project.Tracks.FindIndex(t => t.Id == sid)
            : -1;
        int targetLane = selIdx >= 0 ? Math.Max(0, _project.Tracks[selIdx].LaneIndex) : _project.GetLaneCount();
        clone.LaneIndex = targetLane;
        // Inherit target lane's track-level volume & EQ (fade in/out stays per-clip)
        AudioTrack? laneRef = _project.GetTracksInLane(targetLane).FirstOrDefault(t => !t.IsSilence)
            ?? _project.GetTracksInLane(targetLane).FirstOrDefault();
        if (laneRef is not null)
        {
            clone.Volume = laneRef.Volume;
            clone.EqBand1Db = laneRef.EqBand1Db;
            clone.EqBand2Db = laneRef.EqBand2Db;
            clone.EqBand3Db = laneRef.EqBand3Db;
            clone.EqBand4Db = laneRef.EqBand4Db;
            clone.EqBand5Db = laneRef.EqBand5Db;
            clone.IsMuted = laneRef.IsMuted;
            clone.IsSolo = laneRef.IsSolo;
        }
        int insertIdx = selIdx >= 0 ? selIdx + 1 : _project.Tracks.Count;
        _project.Tracks.Insert(insertIdx, clone);
        _project.EnsureLaneIndices();

        _timeline.SelectedTrackId = clone.Id;
        _timeline.RefreshTimeline();
        UpdateSelectedTrackControls();
        UpdateTimeLabel();
        MarkDirty();
        _lblStatus.Text = $"붙여넣기 완료: {clone.DisplayName} (시작 {AudioEditorService.FormatTime(clone.OffsetSeconds)})";
    }

    private void UpdateUndoButtonState()
    {
        _btnUndo.Enabled = _undoStack.Count > 0;
        _toolTip.SetToolTip(_btnUndo, $"실행 취소 (Ctrl+Z) · {_undoStack.Count}/{MaxUndoSteps}");
    }

    private void MarkDirty()
    {
        _isDirty = true;
        _previewDirty = true;
        UpdateTitle();
    }

    private void UpdateTitle()
    {
        string name = string.IsNullOrWhiteSpace(_projectFilePath)
            ? _project.Name
            : Path.GetFileNameWithoutExtension(_projectFilePath);
        string next = $"{name}{(_isDirty ? " *" : "")} - 오디오 멀티트랙 편집기";
        if (Text != next)
            Text = next;
    }

    private void UpdateTimeLabel()
    {
        string next = $"{AudioEditorService.FormatTime(_timeline.PlayheadSeconds)} / {AudioEditorService.FormatTime(_project.TotalDuration)}";
        if (_lblTime.Text != next)
            _lblTime.Text = next;
    }

    private async Task OnPlayPauseAsync()
    {
        if (_isRenderingPreview) return;

        if (_isPlaying && !_isPaused)
        {
            // Pause
            _isPaused = true;
            _liveRefreshTimer.Stop();
            _liveRefreshPending = false;
            _playTimer.Stop();
            _player.Pause();
            StopVideoStream();
            _btnPlayPause.Text = "▶ 재생";
            return;
        }

        if (_project.GetActiveTracks().Count == 0 && !_project.HasReferenceVideo)
        {
            _lblStatus.Text = "재생할 오디오 트랙 또는 참조 동영상이 없습니다.";
            return;
        }

        double startAt = _timeline.PlayheadSeconds;
        if (startAt >= _project.TotalDuration - 0.05 && _project.TotalDuration > 0.1)
        {
            startAt = 0;
            _timeline.PlayheadSeconds = 0;
        }

        bool hasAudio = _project.GetActiveTracks().Count > 0;
        if (hasAudio && (_previewDirty || !_player.IsOpen))
        {
            bool ok = await RenderPreviewWavAsync();
            if (!ok) return;
        }

        _playStartTime = startAt;
        _playWallClockStart = DateTime.UtcNow;
        _isPlaying = true;
        _isPaused = false;
        _btnPlayPause.Text = "❚❚ 일시정지";

        if (hasAudio && _player.IsOpen)
            _player.PlayFrom(startAt);

        StartVideoStream(startAt);
        _playTimer.Start();
    }

    private async Task<bool> RenderPreviewWavAsync()
    {
        _isRenderingPreview = true;
        _btnPlayPause.Enabled = false;
        _lblStatus.Text = "미리듣기 믹싱 준비 중...";

        try
        {
            _player.Close();
            if (!string.IsNullOrEmpty(_previewWavPath))
                try { File.Delete(_previewWavPath); } catch { }

            _previewWavPath = Path.Combine(Path.GetTempPath(), $"mc_preview_{Guid.NewGuid():N}.wav");
            var res = await AudioEditorService.BounceAsync(_project, _previewWavPath, "WAV");
            if (!res.Success)
            {
                _lblStatus.Text = $"미리듣기 준비 실패: {res.ErrorMessage}";
                return false;
            }

            if (!_player.Load(_previewWavPath))
            {
                _lblStatus.Text = "Windows 오디오 장치를 열 수 없습니다.";
                return false;
            }

            _previewDirty = false;
            _lblStatus.Text = "재생 준비 완료";
            return true;
        }
        finally
        {
            _isRenderingPreview = false;
            _btnPlayPause.Enabled = true;
        }
    }

    private void ScheduleLivePreviewRefresh()
    {
        _liveRefreshPending = true;
        _liveRefreshTimer.Stop();
        _liveRefreshTimer.Start();
    }

    private async Task RefreshLivePreviewAsync()
    {
        if (_isLiveRefreshing || _isRenderingPreview)
            return;

        _isLiveRefreshing = true;
        try
        {
            while (_liveRefreshPending && _isPlaying && !_isPaused && !IsDisposed)
            {
                _liveRefreshPending = false;
                if (_project.GetActiveTracks().Count == 0)
                    break;

                string nextWav = Path.Combine(Path.GetTempPath(), $"mc_preview_{Guid.NewGuid():N}.wav");
                _lblStatus.Text = "EQ 변경 사항 실시간 적용 중...";
                var res = await AudioEditorService.BounceAsync(_project, nextWav, "WAV");
                if (!res.Success)
                {
                    try { File.Delete(nextWav); } catch { }
                    _lblStatus.Text = $"실시간 적용 실패: {res.ErrorMessage}";
                    break;
                }

                if (!_isPlaying || _isPaused || IsDisposed)
                {
                    try { File.Delete(nextWav); } catch { }
                    break;
                }

                double resumeAt = _player.IsOpen && _project.GetActiveTracks().Count > 0
                    ? _player.GetPositionSeconds()
                    : _timeline.PlayheadSeconds;
                resumeAt = Math.Clamp(resumeAt, 0.0, Math.Max(0.0, _project.TotalDuration));

                string? oldWav = _previewWavPath;
                _player.Close();
                if (_player.Load(nextWav))
                {
                    _previewWavPath = nextWav;
                    _previewDirty = false;
                    _playStartTime = resumeAt;
                    _playWallClockStart = DateTime.UtcNow;
                    _player.PlayFrom(resumeAt);
                    _lblStatus.Text = "EQ 변경 사항 적용됨";
                }
                else
                {
                    try { File.Delete(nextWav); } catch { }
                    _lblStatus.Text = "Windows 오디오 장치를 열 수 없습니다.";
                }

                if (!string.IsNullOrEmpty(oldWav) && oldWav != _previewWavPath)
                    try { File.Delete(oldWav); } catch { }
            }
        }
        finally
        {
            _isLiveRefreshing = false;
        }
    }

    private void StopPlayback()
    {
        _liveRefreshTimer.Stop();
        _liveRefreshPending = false;
        _playTimer.Stop();
        _isPlaying = false;
        _isPaused = false;
        _player.Stop();
        StopVideoStream();
        _timeline.PlayheadSeconds = 0;
        _btnPlayPause.Text = "▶ 재생";
        UpdateTimeLabel();
        if (_project.HasReferenceVideo)
            _ = RequestSeekFrameAsync(0);
    }

    private void SeekTo(double seconds)
    {
        seconds = Math.Clamp(seconds, 0, Math.Max(0, _project.TotalDuration));
        _timeline.PlayheadSeconds = seconds;
        UpdateTimeLabel();
        OnPlayheadSeeked(seconds);
    }

    private void OnPlayheadSeeked(double seconds)
    {
        UpdateTimeLabel();
        if (_isPlaying && !_isPaused)
        {
            _playStartTime = seconds;
            _playWallClockStart = DateTime.UtcNow;
            if (_player.IsOpen && _project.GetActiveTracks().Count > 0)
                _player.PlayFrom(seconds);
            StartVideoStream(seconds);
        }
        else if (_project.HasReferenceVideo)
        {
            _ = RequestSeekFrameAsync(seconds);
        }
    }

    private void OnPlayTimerTick()
    {
        if (!_isPlaying || _isPaused) return;

        double pos;
        if (_player.IsOpen && _project.GetActiveTracks().Count > 0)
        {
            pos = _player.GetPositionSeconds();
            string mode = _player.GetMode();
            if (mode == "stopped" && pos >= Math.Max(0, _player.GetLengthSeconds() - 0.15) && !_project.HasReferenceVideo)
            {
                StopPlayback();
                return;
            }
            if (mode == "stopped" && _project.HasReferenceVideo)
                pos = _playStartTime + (DateTime.UtcNow - _playWallClockStart).TotalSeconds;
        }
        else
        {
            pos = _playStartTime + (DateTime.UtcNow - _playWallClockStart).TotalSeconds;
        }

        if (pos >= _project.TotalDuration && _project.TotalDuration > 0.1)
        {
            StopPlayback();
            return;
        }

        _timeline.PlayheadSeconds = pos;
        UpdateTimeLabel();
    }

    private void StartVideoStream(double startSeconds)
    {
        StopVideoStream();
        if (!_project.HasReferenceVideo || string.IsNullOrEmpty(_project.ReferenceVideoPath))
            return;

        _videoCts = new CancellationTokenSource();
        CancellationToken token = _videoCts.Token;
        string path = _project.ReferenceVideoPath;
        double videoPos = Math.Max(0.0, startSeconds + _project.ReferenceVideoTrimStartSeconds);

        _ = Task.Run(async () =>
        {
            await VideoPreviewService.StreamFramesAsync(
                path,
                videoPos,
                fps: 15,
                maxWidth: 480,
                bmp =>
                {
                    if (token.IsCancellationRequested || IsDisposed)
                    {
                        bmp.Dispose();
                        return;
                    }
                    try
                    {
                        BeginInvoke(() =>
                        {
                            if (token.IsCancellationRequested || IsDisposed)
                            {
                                bmp.Dispose();
                                return;
                            }
                            SetPreviewImage(bmp);
                        });
                    }
                    catch
                    {
                        bmp.Dispose();
                    }
                },
                token);
        }, token);
    }

    private void StopVideoStream()
    {
        if (_videoCts is not null)
        {
            _videoCts.Cancel();
            _videoCts.Dispose();
            _videoCts = null;
        }
    }

    private async Task RequestSeekFrameAsync(double seconds)
    {
        if (!_project.HasReferenceVideo || string.IsNullOrEmpty(_project.ReferenceVideoPath))
            return;

        _frameSeekCts?.Cancel();
        _frameSeekCts?.Dispose();
        _frameSeekCts = new CancellationTokenSource();
        CancellationToken token = _frameSeekCts.Token;

        // Short debounce so fast playhead scrubbing doesn't spawn dozens of ffmpeg processes
        try
        {
            await Task.Delay(60, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        string path = _project.ReferenceVideoPath;
        double videoPos = Math.Max(0.0, seconds + _project.ReferenceVideoTrimStartSeconds);
        Bitmap? bmp = await VideoPreviewService.ExtractFrameAsync(path, videoPos, 480, token);
        if (bmp is null) return;
        if (token.IsCancellationRequested || IsDisposed)
        {
            bmp.Dispose();
            return;
        }
        SetPreviewImage(bmp);
    }

    private void SetPreviewImage(Image? next)
    {
        Image? old = _picVideo.Image;
        _picVideo.Image = next;
        old?.Dispose();
    }

    private void OnSaveProject()
    {
        if (string.IsNullOrWhiteSpace(_projectFilePath))
        {
            using var dlg = new SaveFileDialog
            {
                Title = "오디오 프로젝트 저장",
                Filter = $"MultiConverter 프로젝트 (*{AudioProjectStore.FileExtension})|*{AudioProjectStore.FileExtension}|JSON (*.json)|*.json",
                DefaultExt = AudioProjectStore.FileExtension.TrimStart('.'),
                FileName = $"{_project.Name}{AudioProjectStore.FileExtension}"
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _projectFilePath = dlg.FileName;
            _project.Name = Path.GetFileNameWithoutExtension(dlg.FileName);
        }

        try
        {
            AudioProjectStore.Save(_project, _projectFilePath);
            _isDirty = false;
            UpdateTitle();
            _lblStatus.Text = $"프로젝트 저장 완료 · {Path.GetFileName(_projectFilePath)}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"프로젝트 저장 중 오류가 발생했습니다:\n{ex.Message}", "오류",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task OnOpenProjectAsync()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "오디오 프로젝트 열기",
            Filter = $"MultiConverter 프로젝트 (*{AudioProjectStore.FileExtension})|*{AudioProjectStore.FileExtension}|JSON (*.json)|*.json"
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            await LoadProjectFromFileAsync(dlg.FileName);
    }

    private async Task LoadProjectFromFileAsync(string path)
    {
        StopPlayback();
        try
        {
            AudioProject loaded = AudioProjectStore.Load(path);
            _project = loaded;
            _projectFilePath = path;
            _timeline.Project = _project;
            _timeline.SelectedTrackId = _project.Tracks.FirstOrDefault()?.Id;
            _previewDirty = true;
            _isDirty = false;

            _trkMasterVol.Value = Math.Clamp((int)Math.Round(_project.MasterVolume * 100), _trkMasterVol.Minimum, _trkMasterVol.Maximum);
            _lblMasterVol.Text = $"{_trkMasterVol.Value}%";
            if (_cmbFormat.Items.Contains(_project.ExportFormat))
                _cmbFormat.SelectedItem = _project.ExportFormat;

            UpdateVideoPanelVisibility();
            if (_project.HasReferenceVideo)
            {
                _lblVideoName.Text = Path.GetFileName(_project.ReferenceVideoPath);
                if (_project.ReferenceVideoDuration <= 0 && !string.IsNullOrEmpty(_project.ReferenceVideoPath))
                    _project.ReferenceVideoDuration = await AudioEditorService.ProbeDurationAsync(_project.ReferenceVideoPath);
                SyncVideoTrimControls();
                await RequestSeekFrameAsync(0);
                if (!string.IsNullOrEmpty(_project.ReferenceVideoPath))
                    LoadVideoThumbnailsInBackground(_project.ReferenceVideoPath, _project.ReferenceVideoDuration);
            }
            else
            {
                _timeline.ClearVideoThumbnails();
                SyncVideoTrimControls();
                SetPreviewImage(null);
            }

            // Reload waveforms for existing audio tracks
            foreach (AudioTrack track in _project.Tracks.Where(t => !t.IsMissingFile))
            {
                if (track.SourceDuration <= 0)
                    track.SourceDuration = await AudioEditorService.ProbeDurationAsync(track.FilePath);
                track.WaveformPeaks = await AudioEditorService.ExtractWaveformPeaksAsync(track.FilePath, 260);
            }

            _timeline.RefreshTimeline();
            UpdateSelectedTrackControls();
            UpdateTimeLabel();
            UpdateTitle();

            int missing = _project.Tracks.Count(t => t.IsMissingFile);
            _lblStatus.Text = missing > 0
                ? $"프로젝트 로드 완료 · 찾을 수 없는 파일 {missing}개 있음"
                : $"프로젝트 로드 완료 · 트랙 {_project.Tracks.Count}개";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"프로젝트를 열 수 없습니다:\n{ex.Message}", "오류",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task OnBounceAsync()
    {
        if (_project.GetActiveTracks().Count == 0)
        {
            MessageBox.Show(this, "바운싱할 활성 오디오 트랙이 없습니다.", "알림",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        string fmt = (_cmbFormat.SelectedItem as string ?? "MP3").Trim().ToUpperInvariant();
        string ext = fmt.ToLowerInvariant();
        string defaultName = string.IsNullOrWhiteSpace(_projectFilePath)
            ? $"bounced_mix.{ext}"
            : $"{Path.GetFileNameWithoutExtension(_projectFilePath)}_mix.{ext}";

        using var dlg = new SaveFileDialog
        {
            Title = $"멀티트랙을 {fmt} 파일 하나로 바운싱",
            Filter = $"{fmt} 파일 (*.{ext})|*.{ext}|모든 파일 (*.*)|*.*",
            DefaultExt = ext,
            FileName = defaultName,
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        StopPlayback();
        _btnBounce.Enabled = false;
        _lblStatus.Text = $"바운싱 진행 중... ({fmt})";

        _bounceCts = new CancellationTokenSource();
        ConversionResult res = await AudioEditorService.BounceAsync(_project, dlg.FileName, fmt, _bounceCts.Token);
        _bounceCts.Dispose();
        _bounceCts = null;
        _btnBounce.Enabled = true;

        if (res.Success)
        {
            _lblStatus.Text = $"바운싱 완료 · {Path.GetFileName(dlg.FileName)}";
            MessageBox.Show(this, $"바운싱이 완료되었습니다.\n{dlg.FileName}", "완료",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            _lblStatus.Text = $"바운싱 실패 · {res.ErrorMessage}";
            MessageBox.Show(this, $"바운싱 중 오류가 발생했습니다:\n{res.ErrorMessage}", "오류",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnFormClosingHandler(object? sender, FormClosingEventArgs e)
    {
        if (_isDirty && (_project.Tracks.Count > 0 || _project.HasReferenceVideo))
        {
            DialogResult ans = MessageBox.Show(
                this,
                "저장하지 않은 변경 사항이 있습니다. 저장하시겠습니까?",
                "오디오 편집기",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (ans == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (ans == DialogResult.Yes)
            {
                OnSaveProject();
                if (_isDirty)
                {
                    e.Cancel = true;
                    return;
                }
            }
        }

        _playTimer.Stop();
        _bounceCts?.Cancel();
        _thumbCts?.Cancel();
        StopVideoStream();
        _frameSeekCts?.Cancel();
        _player.Dispose();
        SetPreviewImage(null);
        if (!string.IsNullOrEmpty(_previewWavPath))
            try { File.Delete(_previewWavPath); } catch { }
    }
}
