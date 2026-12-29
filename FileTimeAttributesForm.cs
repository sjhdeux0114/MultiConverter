using System.Reflection;
using MultiConverter.Models;
using MultiConverter.Services;

namespace MultiConverter;

public sealed class FileTimeAttributesForm : Form
{
    private readonly List<string> _targetFiles;
    private readonly ToolTip _toolTip = new();

    private sealed class TimestampRowControls
    {
        public required CheckBox ChkDate { get; init; }
        public required DateTimePicker DtpDate { get; init; }
        public required CheckBox ChkTime { get; init; }
        public required DateTimePicker DtpTime { get; init; }
        public required CheckBox ChkAdd { get; init; }
        public required NumericUpDown NumAdd { get; init; }
        public required ComboBox CmbUnit { get; init; }
    }

    // Header
    private readonly Label _lblTargetInfo = new();
    private readonly Button _btnSelectFiles = new();
    private readonly Button _btnClearFiles = new();

    // Timestamp rows
    private TimestampRowControls _createdRow = null!;
    private TimestampRowControls _modifiedRow = null!;
    private TimestampRowControls _accessedRow = null!;

    // Options
    private readonly CheckBox _chkGmt = new();
    private readonly CheckBox _chkSequence = new();
    private readonly CheckBox _chkCopyFrom = new();
    private readonly ComboBox _cmbCopySource = new();
    private readonly Label _lblCopyTo = new();
    private readonly CheckBox _chkCopyToCreated = new();
    private readonly CheckBox _chkCopyToModified = new();
    private readonly CheckBox _chkCopyToAccessed = new();

    // File Attributes
    private readonly ComboBox _cmbArchive = new();
    private readonly ComboBox _cmbReadOnly = new();
    private readonly ComboBox _cmbTemporary = new();
    private readonly ComboBox _cmbHidden = new();
    private readonly ComboBox _cmbSystem = new();

    // Bottom buttons
    private readonly Button _btnApply = new();
    private readonly Button _btnSaveSettings = new();
    private readonly Button _btnLoadSettings = new();
    private readonly Button _btnFillFromFile = new();
    private readonly Button _btnFillNow = new();
    private readonly Button _btnCancel = new();

    public FileTimeAttributesForm(IEnumerable<string>? initialFiles = null)
    {
        _targetFiles = initialFiles?
            .Where(p => File.Exists(p) || Directory.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "파일 날짜 / 속성 변경";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimumSize = new Size(800, 0);
        BackColor = Color.FromArgb(248, 250, 252);
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        AllowDrop = true;
        LoadAppIcon();

        BuildLayout();
        WireEvents();
        ResumeLayout(false);
        PerformLayout();

        // Automatically restore last-used settings
        FileTimeSettings last = FileTimeSettingsStore.LoadLast();
        ApplySettingsToUi(last);
        UpdateTargetInfo();
        UpdateControlStates();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UI.ModernTheme.EnsureControlTextsFit(this);
        PerformLayout();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UI.ModernTheme.EnsureControlTextsFit(this);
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
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(14, 12, 14, 14),
            BackColor = Color.FromArgb(248, 250, 252)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Target files header
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // File Date / Time group
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // File Attributes group
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // Bottom buttons

        // --- Row 0: Target file info bar ---
        var targetBar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10)
        };
        targetBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        targetBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        targetBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _lblTargetInfo.Dock = DockStyle.Fill;
        _lblTargetInfo.TextAlign = ContentAlignment.MiddleLeft;
        _lblTargetInfo.ForeColor = Color.FromArgb(51, 65, 85);
        _lblTargetInfo.AutoEllipsis = true;

        StyleSecondaryButton(_btnSelectFiles, "파일 추가...", 96, 30);
        _btnSelectFiles.Margin = new Padding(6, 0, 4, 0);
        StyleSecondaryButton(_btnClearFiles, "목록 비우기", 96, 30);
        _btnClearFiles.Margin = Padding.Empty;

        targetBar.Controls.Add(_lblTargetInfo, 0, 0);
        targetBar.Controls.Add(_btnSelectFiles, 1, 0);
        targetBar.Controls.Add(_btnClearFiles, 2, 0);

        // --- Row 1: GroupBox "파일 날짜 / 시간" ---
        var grpDateTime = new GroupBox
        {
            Text = "파일 날짜 / 시간",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0, 0, 0, 10),
            ForeColor = Color.FromArgb(30, 41, 59),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
        };

        var dtGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 8,
            RowCount = 6,
            AutoSize = true,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular)
        };
        dtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f)); // Label
        dtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 24f));  // ChkDate
        dtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132f)); // DtpDate
        dtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 24f));  // ChkTime
        dtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 136f)); // DtpTime
        dtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68f));  // ChkAdd
        dtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));  // NumAdd
        dtGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));  // CmbUnit

        _createdRow = AddTimestampRow(dtGrid, 0, "만든 날짜:");
        _modifiedRow = AddTimestampRow(dtGrid, 1, "수정한 날짜:");
        _accessedRow = AddTimestampRow(dtGrid, 2, "액세스한 날짜:");

        // Row 3: GMT & Sequence Mode
        _chkGmt.Text = "GMT(UTC) 기준으로 시간 지정";
        _chkGmt.AutoSize = true;
        _chkGmt.Margin = new Padding(2, 12, 0, 4);
        dtGrid.SetColumnSpan(_chkGmt, 3);
        dtGrid.Controls.Add(_chkGmt, 0, 3);

        _chkSequence.Text = "날짜/시간 순차 증가 모드";
        _chkSequence.AutoSize = true;
        _chkSequence.Margin = new Padding(6, 12, 0, 4);
        dtGrid.SetColumnSpan(_chkSequence, 5);
        dtGrid.Controls.Add(_chkSequence, 3, 3);
        _toolTip.SetToolTip(_chkSequence, "체크하면 '더하기' 값을 파일 순서(0, 1, 2...)에 곱해 순차적으로 증가/감소시킵니다.");

        // Row 4: Copy Time From...
        _chkCopyFrom.Text = "시간 복사 원본...";
        _chkCopyFrom.AutoSize = true;
        _chkCopyFrom.Margin = new Padding(2, 10, 4, 2);
        dtGrid.SetColumnSpan(_chkCopyFrom, 2);
        dtGrid.Controls.Add(_chkCopyFrom, 0, 4);

        _cmbCopySource.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbCopySource.Dock = DockStyle.Fill;
        _cmbCopySource.Margin = new Padding(0, 8, 8, 2);
        _cmbCopySource.Items.AddRange(["만든 날짜", "수정한 날짜", "액세스한 날짜"]);
        _cmbCopySource.SelectedIndex = 1;
        dtGrid.SetColumnSpan(_cmbCopySource, 2);
        dtGrid.Controls.Add(_cmbCopySource, 2, 4);

        // Row 5: Copy To
        _lblCopyTo.Text = "복사 대상:";
        _lblCopyTo.AutoSize = true;
        _lblCopyTo.Anchor = AnchorStyles.Left;
        _lblCopyTo.Margin = new Padding(2, 8, 4, 2);
        dtGrid.Controls.Add(_lblCopyTo, 0, 5);

        var copyToPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = false,
            Margin = new Padding(0, 6, 0, 0)
        };
        _chkCopyToCreated.Text = "만든 날짜";
        _chkCopyToCreated.AutoSize = true;
        _chkCopyToCreated.Margin = new Padding(0, 0, 16, 0);

        _chkCopyToModified.Text = "수정한 날짜";
        _chkCopyToModified.AutoSize = true;
        _chkCopyToModified.Margin = new Padding(0, 0, 16, 0);

        _chkCopyToAccessed.Text = "액세스한 날짜";
        _chkCopyToAccessed.AutoSize = true;
        _chkCopyToAccessed.Margin = new Padding(0, 0, 0, 0);

        copyToPanel.Controls.AddRange([_chkCopyToCreated, _chkCopyToModified, _chkCopyToAccessed]);
        dtGrid.SetColumnSpan(copyToPanel, 7);
        dtGrid.Controls.Add(copyToPanel, 1, 5);

        grpDateTime.Controls.Add(dtGrid);

        // --- Row 2: GroupBox "파일 속성" ---
        var grpAttrs = new GroupBox
        {
            Text = "파일 속성",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0, 0, 0, 12),
            ForeColor = Color.FromArgb(30, 41, 59),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
        };

        var attrGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 3,
            AutoSize = true,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular)
        };
        attrGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96f));
        attrGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160f));
        attrGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48f));
        attrGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76f));
        attrGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160f));

        AddAttributeRow(attrGrid, 0, 0, "보관:", _cmbArchive);
        AddAttributeRow(attrGrid, 1, 0, "읽기 전용:", _cmbReadOnly);
        AddAttributeRow(attrGrid, 2, 0, "임시:", _cmbTemporary);
        AddAttributeRow(attrGrid, 0, 3, "숨김:", _cmbHidden);
        AddAttributeRow(attrGrid, 1, 3, "시스템:", _cmbSystem);

        grpAttrs.Controls.Add(attrGrid);

        // --- Row 3: Bottom Buttons ---
        var btnPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Margin = new Padding(0, 4, 0, 0)
        };

        StylePrimaryButton(_btnApply, "실행", 86, 34);
        StyleSecondaryButton(_btnSaveSettings, "설정 저장", 96, 34);
        StyleSecondaryButton(_btnLoadSettings, "설정 불러오기", 116, 34);
        StyleSecondaryButton(_btnFillFromFile, "파일에서 날짜 가져오기", 172, 34);
        StyleSecondaryButton(_btnFillNow, "현재 시간 채우기", 130, 34);
        StyleSecondaryButton(_btnCancel, "취소", 80, 34);
        _btnCancel.Margin = Padding.Empty;

        _toolTip.SetToolTip(_btnSaveSettings, "현재 날짜/시간 및 속성 형식을 JSON 파일로 저장합니다.");
        _toolTip.SetToolTip(_btnLoadSettings, "저장해 둔 날짜/시간 및 속성 형식(JSON)을 불러옵니다.");
        _toolTip.SetToolTip(_btnFillFromFile, "대상 목록의 첫 번째 파일(또는 직접 선택한 파일)에서 날짜/시간을 가져옵니다.");
        _toolTip.SetToolTip(_btnFillNow, "모든 항목을 현재 시스템 날짜/시간으로 채웁니다.");

        btnPanel.Controls.AddRange([
            _btnApply,
            _btnSaveSettings,
            _btnLoadSettings,
            _btnFillFromFile,
            _btnFillNow,
            _btnCancel
        ]);

        root.Controls.Add(targetBar, 0, 0);
        root.Controls.Add(grpDateTime, 0, 1);
        root.Controls.Add(grpAttrs, 0, 2);
        root.Controls.Add(btnPanel, 0, 3);

        Controls.Add(root);
        AcceptButton = _btnApply;
        CancelButton = _btnCancel;
    }

    private TimestampRowControls AddTimestampRow(TableLayoutPanel grid, int rowIndex, string labelText)
    {
        var lbl = new Label
        {
            Text = labelText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(2, 6, 4, 6)
        };

        var chkDate = new CheckBox
        {
            Anchor = AnchorStyles.Left,
            AutoSize = true,
            Margin = new Padding(2, 6, 0, 6)
        };

        var dtpDate = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "yyyy-MM-dd",
            ShowUpDown = false,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 12, 4)
        };

        var chkTime = new CheckBox
        {
            Anchor = AnchorStyles.Left,
            AutoSize = true,
            Margin = new Padding(2, 6, 0, 6)
        };

        var dtpTime = new DateTimePicker
        {
            Format = DateTimePickerFormat.Custom,
            CustomFormat = "tt h:mm:ss",
            ShowUpDown = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 12, 4)
        };

        var chkAdd = new CheckBox
        {
            Text = "더하기",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 2, 6)
        };

        var numAdd = new NumericUpDown
        {
            Minimum = -99999,
            Maximum = 99999,
            Value = 5,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 6, 4)
        };

        var cmbUnit = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 4)
        };
        cmbUnit.Items.AddRange(["초", "분", "시간", "일", "월", "년"]);
        cmbUnit.SelectedIndex = 2;

        grid.Controls.Add(lbl, 0, rowIndex);
        grid.Controls.Add(chkDate, 1, rowIndex);
        grid.Controls.Add(dtpDate, 2, rowIndex);
        grid.Controls.Add(chkTime, 3, rowIndex);
        grid.Controls.Add(dtpTime, 4, rowIndex);
        grid.Controls.Add(chkAdd, 5, rowIndex);
        grid.Controls.Add(numAdd, 6, rowIndex);
        grid.Controls.Add(cmbUnit, 7, rowIndex);

        return new TimestampRowControls
        {
            ChkDate = chkDate,
            DtpDate = dtpDate,
            ChkTime = chkTime,
            DtpTime = dtpTime,
            ChkAdd = chkAdd,
            NumAdd = numAdd,
            CmbUnit = cmbUnit
        };
    }

    private static void AddAttributeRow(TableLayoutPanel grid, int row, int labelCol, string labelText, ComboBox cmb)
    {
        var lbl = new Label
        {
            Text = labelText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(2, 6, 4, 6)
        };

        cmb.DropDownStyle = ComboBoxStyle.DropDownList;
        cmb.Dock = DockStyle.Fill;
        cmb.Margin = new Padding(0, 4, 0, 4);
        cmb.Items.AddRange(["변경 안 함", "설정", "해제"]);
        cmb.SelectedIndex = 0;

        grid.Controls.Add(lbl, labelCol, row);
        grid.Controls.Add(cmb, labelCol + 1, row);
    }

    private static void StylePrimaryButton(Button btn, string text, int width, int height)
    {
        btn.Text = text;
        btn.AutoSize = true;
        btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btn.MinimumSize = new Size(width, height);
        btn.Padding = new Padding(10, 0, 10, 0);
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = 0;
        btn.BackColor = Color.FromArgb(37, 99, 235);
        btn.ForeColor = Color.White;
        btn.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        btn.Cursor = Cursors.Hand;
        btn.Margin = new Padding(0, 0, 8, 0);
    }

    private static void StyleSecondaryButton(Button btn, string text, int width, int height)
    {
        btn.Text = text;
        btn.AutoSize = true;
        btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btn.MinimumSize = new Size(width, height);
        btn.Padding = new Padding(10, 0, 10, 0);
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
        btn.FlatAppearance.BorderSize = 1;
        btn.BackColor = Color.White;
        btn.ForeColor = Color.FromArgb(30, 41, 59);
        btn.Cursor = Cursors.Hand;
        btn.Margin = new Padding(0, 0, 8, 0);
    }

    private void WireEvents()
    {
        WireRowEvents(_createdRow);
        WireRowEvents(_modifiedRow);
        WireRowEvents(_accessedRow);

        _chkCopyFrom.CheckedChanged += (_, _) => UpdateControlStates();
        _btnSelectFiles.Click += (_, _) => OnSelectFiles();
        _btnClearFiles.Click += (_, _) =>
        {
            _targetFiles.Clear();
            UpdateTargetInfo();
        };

        _btnApply.Click += (_, _) => OnApply();
        _btnSaveSettings.Click += (_, _) => OnSaveSettings();
        _btnLoadSettings.Click += (_, _) => OnLoadSettings();
        _btnFillFromFile.Click += (_, _) => OnFillFromFile();
        _btnFillNow.Click += (_, _) => OnFillCurrentTime();
        _btnCancel.Click += (_, _) => Close();

        DragEnter += (_, e) =>
        {
            e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files)
                AddTargetPaths(files);
        };

        Disposed += (_, _) => _toolTip.Dispose();
    }

    private void WireRowEvents(TimestampRowControls row)
    {
        row.ChkDate.CheckedChanged += (_, _) => UpdateControlStates();
        row.ChkTime.CheckedChanged += (_, _) => UpdateControlStates();
        row.ChkAdd.CheckedChanged += (_, _) => UpdateControlStates();
    }

    private void UpdateControlStates()
    {
        bool directEnabled = !_chkCopyFrom.Checked;
        UpdateRowState(_createdRow, directEnabled);
        UpdateRowState(_modifiedRow, directEnabled);
        UpdateRowState(_accessedRow, directEnabled);
        _chkSequence.Enabled = directEnabled;

        bool copyEnabled = _chkCopyFrom.Checked;
        _cmbCopySource.Enabled = copyEnabled;
        _lblCopyTo.Enabled = copyEnabled;
        _chkCopyToCreated.Enabled = copyEnabled;
        _chkCopyToModified.Enabled = copyEnabled;
        _chkCopyToAccessed.Enabled = copyEnabled;
    }

    private static void UpdateRowState(TimestampRowControls row, bool groupEnabled)
    {
        row.ChkDate.Enabled = groupEnabled;
        row.DtpDate.Enabled = groupEnabled && row.ChkDate.Checked;
        row.ChkTime.Enabled = groupEnabled;
        row.DtpTime.Enabled = groupEnabled && row.ChkTime.Checked;
        row.ChkAdd.Enabled = groupEnabled;
        row.NumAdd.Enabled = groupEnabled && row.ChkAdd.Checked;
        row.CmbUnit.Enabled = groupEnabled && row.ChkAdd.Checked;
    }

    private void UpdateTargetInfo()
    {
        if (_targetFiles.Count == 0)
        {
            _lblTargetInfo.Text = "대상 파일: 없음 ('파일 추가...' 버튼 또는 창으로 드래그 앤 드롭)";
            _btnClearFiles.Enabled = false;
        }
        else if (_targetFiles.Count == 1)
        {
            _lblTargetInfo.Text = $"대상 파일: 1개 ({Path.GetFileName(_targetFiles[0])})";
            _btnClearFiles.Enabled = true;
        }
        else
        {
            _lblTargetInfo.Text = $"대상 파일: {_targetFiles.Count}개 ({Path.GetFileName(_targetFiles[0])} 외 {_targetFiles.Count - 1}개)";
            _btnClearFiles.Enabled = true;
        }
    }

    private void AddTargetPaths(IEnumerable<string> paths)
    {
        foreach (string p in paths)
        {
            if (Directory.Exists(p))
            {
                try
                {
                    foreach (string f in Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories))
                    {
                        if (!_targetFiles.Contains(f, StringComparer.OrdinalIgnoreCase))
                            _targetFiles.Add(f);
                    }
                }
                catch { }
            }
            else if (File.Exists(p) && !_targetFiles.Contains(p, StringComparer.OrdinalIgnoreCase))
            {
                _targetFiles.Add(p);
            }
        }
        UpdateTargetInfo();
    }

    private void OnSelectFiles()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "날짜/속성을 변경할 파일 선택 (다중 선택 가능)",
            Multiselect = true,
            Filter = "모든 파일 (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == DialogResult.OK)
            AddTargetPaths(dlg.FileNames);
    }

    private FileTimeSettings ReadSettingsFromUi()
    {
        return new FileTimeSettings
        {
            Created = ReadRow(_createdRow),
            Modified = ReadRow(_modifiedRow),
            Accessed = ReadRow(_accessedRow),
            UseGmt = _chkGmt.Checked,
            SequenceMode = _chkSequence.Checked,
            CopyTimeEnabled = _chkCopyFrom.Checked,
            CopySource = (TimeField)Math.Clamp(_cmbCopySource.SelectedIndex, 0, 2),
            CopyToCreated = _chkCopyToCreated.Checked,
            CopyToModified = _chkCopyToModified.Checked,
            CopyToAccessed = _chkCopyToAccessed.Checked,
            Archive = (AttributeAction)Math.Clamp(_cmbArchive.SelectedIndex, 0, 2),
            ReadOnly = (AttributeAction)Math.Clamp(_cmbReadOnly.SelectedIndex, 0, 2),
            Temporary = (AttributeAction)Math.Clamp(_cmbTemporary.SelectedIndex, 0, 2),
            Hidden = (AttributeAction)Math.Clamp(_cmbHidden.SelectedIndex, 0, 2),
            System = (AttributeAction)Math.Clamp(_cmbSystem.SelectedIndex, 0, 2)
        };
    }

    private static TimestampRule ReadRow(TimestampRowControls row)
    {
        return new TimestampRule
        {
            DateEnabled = row.ChkDate.Checked,
            TimeEnabled = row.ChkTime.Checked,
            Date = row.DtpDate.Value.ToString("yyyy-MM-dd"),
            Time = row.DtpTime.Value.ToString("HH:mm:ss"),
            AddEnabled = row.ChkAdd.Checked,
            AddAmount = (int)row.NumAdd.Value,
            AddUnit = (TimeOffsetUnit)Math.Clamp(row.CmbUnit.SelectedIndex, 0, 5)
        };
    }

    private void ApplySettingsToUi(FileTimeSettings s)
    {
        ApplyRow(_createdRow, s.Created);
        ApplyRow(_modifiedRow, s.Modified);
        ApplyRow(_accessedRow, s.Accessed);

        _chkGmt.Checked = s.UseGmt;
        _chkSequence.Checked = s.SequenceMode;

        _chkCopyFrom.Checked = s.CopyTimeEnabled;
        _cmbCopySource.SelectedIndex = Math.Clamp((int)s.CopySource, 0, 2);
        _chkCopyToCreated.Checked = s.CopyToCreated;
        _chkCopyToModified.Checked = s.CopyToModified;
        _chkCopyToAccessed.Checked = s.CopyToAccessed;

        _cmbArchive.SelectedIndex = Math.Clamp((int)s.Archive, 0, 2);
        _cmbReadOnly.SelectedIndex = Math.Clamp((int)s.ReadOnly, 0, 2);
        _cmbTemporary.SelectedIndex = Math.Clamp((int)s.Temporary, 0, 2);
        _cmbHidden.SelectedIndex = Math.Clamp((int)s.Hidden, 0, 2);
        _cmbSystem.SelectedIndex = Math.Clamp((int)s.System, 0, 2);

        UpdateControlStates();
    }

    private static void ApplyRow(TimestampRowControls row, TimestampRule rule)
    {
        row.ChkDate.Checked = rule.DateEnabled;
        row.ChkTime.Checked = rule.TimeEnabled;

        DateTime combined = rule.GetCombinedDateTime();
        DateTime safeDate = ClampDateTime(combined, row.DtpDate.MinDate, row.DtpDate.MaxDate);
        row.DtpDate.Value = safeDate;
        row.DtpTime.Value = safeDate;

        row.ChkAdd.Checked = rule.AddEnabled;
        row.NumAdd.Value = Math.Clamp(rule.AddAmount, (int)row.NumAdd.Minimum, (int)row.NumAdd.Maximum);
        row.CmbUnit.SelectedIndex = Math.Clamp((int)rule.AddUnit, 0, 5);
    }

    private static DateTime ClampDateTime(DateTime value, DateTime min, DateTime max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }

    private void OnApply()
    {
        if (_targetFiles.Count == 0)
        {
            MessageBox.Show(
                this,
                "변경할 대상 파일이 없습니다.\n'파일 추가...' 버튼으로 파일을 선택하거나 창으로 드래그 앤 드롭하세요.",
                "알림",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        FileTimeSettings settings = ReadSettingsFromUi();
        // Always persist the last-used configuration
        FileTimeSettingsStore.SaveLast(settings);

        FileTimeApplySummary summary = FileTimeService.Apply(_targetFiles, settings);

        if (summary.FailedCount == 0)
        {
            MessageBox.Show(
                this,
                $"총 {summary.SuccessCount}개 파일의 날짜/속성이 변경되었습니다.",
                "완료",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            DialogResult = DialogResult.OK;
            Close();
        }
        else
        {
            string details = string.Join("\n", summary.Errors.Take(10));
            if (summary.Errors.Count > 10)
                details += $"\n... 외 {summary.Errors.Count - 10}건";

            MessageBox.Show(
                this,
                $"성공: {summary.SuccessCount}개, 실패: {summary.FailedCount}개\n\n{details}",
                "일부 실패",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnSaveSettings()
    {
        using var dlg = new SaveFileDialog
        {
            Title = "날짜/속성 설정 저장",
            Filter = "JSON 설정 파일 (*.json)|*.json",
            DefaultExt = "json",
            FileName = "날짜설정.json",
            OverwritePrompt = true
        };

        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            FileTimeSettings settings = ReadSettingsFromUi();
            FileTimeSettingsStore.SaveToFile(dlg.FileName, settings);
            FileTimeSettingsStore.SaveLast(settings);
            MessageBox.Show(this, "설정을 저장했습니다.", "저장 완료", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"설정 저장 중 오류가 발생했습니다:\n{ex.Message}", "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnLoadSettings()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "날짜/속성 설정 불러오기",
            Filter = "JSON 설정 파일 (*.json)|*.json|모든 파일 (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        try
        {
            FileTimeSettings settings = FileTimeSettingsStore.LoadFromFile(dlg.FileName);
            ApplySettingsToUi(settings);
            FileTimeSettingsStore.SaveLast(settings);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"설정 불러오기 중 오류가 발생했습니다:\n{ex.Message}", "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnFillFromFile()
    {
        string? sourcePath = _targetFiles.FirstOrDefault(File.Exists);
        if (sourcePath is null)
        {
            using var dlg = new OpenFileDialog
            {
                Title = "날짜/시간을 가져올 파일 선택",
                Filter = "모든 파일 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            sourcePath = dlg.FileName;
        }

        try
        {
            var (created, modified, accessed) = FileTimeService.ReadTimestamps(sourcePath, _chkGmt.Checked);
            SetRowDateTime(_createdRow, created);
            SetRowDateTime(_modifiedRow, modified);
            SetRowDateTime(_accessedRow, accessed);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"파일 날짜를 읽어오지 못했습니다:\n{ex.Message}", "오류", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void OnFillCurrentTime()
    {
        DateTime now = _chkGmt.Checked ? DateTime.UtcNow : DateTime.Now;
        SetRowDateTime(_createdRow, now);
        SetRowDateTime(_modifiedRow, now);
        SetRowDateTime(_accessedRow, now);
    }

    private static void SetRowDateTime(TimestampRowControls row, DateTime dt)
    {
        DateTime safe = ClampDateTime(dt, row.DtpDate.MinDate, row.DtpDate.MaxDate);
        row.DtpDate.Value = safe;
        row.DtpTime.Value = safe;
    }
}
