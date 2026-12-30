using System.ComponentModel;
using System.Drawing.Drawing2D;
using MultiConverter.Models;
using MultiConverter.Services;
using MultiConverter.UI;

namespace MultiConverter;

public sealed class AudioTimelineControl : Control
{
    private const int HeaderWidth = 248;
    private const int RulerHeight = 28;
    private const int VideoLaneHeightConst = 52;
    private const int LaneHeight = 72;
    private const int ClipPaddingY = 8;
    private const int TrimHandleWidth = 10;

    private int VideoLaneHeight => _project.HasReferenceVideo ? VideoLaneHeightConst : 0;
    private int LanesTop => RulerHeight + VideoLaneHeight;

    private static readonly Color[] TrackPalette =
    [
        Color.FromArgb(59, 130, 246),   // Blue
        Color.FromArgb(16, 185, 129),   // Emerald
        Color.FromArgb(139, 92, 246),   // Violet
        Color.FromArgb(245, 158, 11),   // Amber
        Color.FromArgb(236, 72, 153),   // Pink
        Color.FromArgb(20, 184, 166),   // Teal
    ];

    private enum DragMode
    {
        None,
        MoveOffset,
        TrimStart,
        TrimEnd,
        FadeIn,
        FadeOut,
        TrackVolume,
        VideoTrimStart,
        ScrubPlayhead,
        ReorderTrack
    }

    private AudioProject _project = new();
    private Guid? _selectedTrackId;
    private double _pixelsPerSecond = 60.0;
    private double _scrollX;
    private int _scrollY;
    private double _playheadSeconds;

    private DragMode _dragMode = DragMode.None;
    private int _dragTrackIndex = -1;
    private int _dragStartMouseX;
    private double _dragOrigOffset;
    private double _dragOrigTrimStart;
    private double _dragOrigTrimEnd;
    private double _dragOrigFade;
    private int _dropTargetIndex = -1;
    private double _videoContextMenuSec;
    private Guid? _audioContextTrackId;
    private double _audioContextMenuSec;

    private List<Bitmap> _videoThumbnails = [];
    private readonly ContextMenuStrip _videoContextMenu = new();
    private readonly ToolStripMenuItem _miTrimToClick = new("이 위치까지 앞부분 자르기");
    private readonly ToolStripMenuItem _miTrimEndToClick = new("이 위치부터 뒷부분 삭제");
    private readonly ToolStripMenuItem _miTrimToPlayhead = new("플레이헤드 위치까지 앞부분 자르기");
    private readonly ToolStripMenuItem _miTrimEndToPlayhead = new("플레이헤드 위치부터 뒷부분 삭제");
    private readonly ToolStripMenuItem _miResetVideoTrim = new("자르기 전체 복원 (원본 길이)");
    private readonly ToolStripMenuItem _miRemoveVideo = new("영상 제거");

    private readonly ContextMenuStrip _audioContextMenu = new();
    private readonly ToolStripMenuItem _miSplitAtClick = new("이 위치에서 자르기(분리)");
    private readonly ToolStripMenuItem _miSplitAtPlayhead = new("플레이헤드 위치에서 자르기(분리)");
    private readonly ToolStripMenuItem _miCopyAudioTrack = new("복사 (Ctrl+C)");
    private readonly ToolStripMenuItem _miPasteAudioTrack = new("여기에 붙여넣기 (Ctrl+V)");
    private readonly ToolStripMenuItem _miSilenceAtClick = new("이 위치에 무음 넣기...");
    private readonly ToolStripMenuItem _miSilenceAtPlayhead = new("플레이헤드 위치에 무음 넣기...");
    private readonly ToolStripMenuItem _miRemoveAudioTrack = new("이 클립 삭제");

    private readonly HScrollBar _hScroll = new();
    private readonly VScrollBar _vScroll = new();

    // Cached fonts to avoid per-frame allocations during drag/scroll
    private readonly Font _fontBold = new("Segoe UI", 9f, FontStyle.Bold);
    private readonly Font _fontSmall = new("Segoe UI", 7.8f, FontStyle.Regular);
    private readonly Font _fontSmallBold = new("Segoe UI", 7.8f, FontStyle.Bold);
    private readonly Font _fontVideoTitle = new("Segoe UI", 8.5f, FontStyle.Bold);
    private readonly Font _fontHint = new("Segoe UI", 10f, FontStyle.Regular);
    private readonly Font _fontCloseBtn = new("Segoe UI", 9.5f, FontStyle.Bold);

    public event Action<Guid?>? SelectedTrackChanged;
    public event Action? EditStarting;
    public event Action? TrackModified;
    public event Action<Guid>? TrackRemoveRequested;
    public event Action<Guid>? TrackCopyRequested;
    public event Action<double>? TrackPasteRequested;
    public event Action<Guid, double>? SilenceInsertRequested;
    public event Action<Guid, double>? TrackSplitRequested;
    public event Action? VideoRemoveRequested;
    public event Action? VideoTrimChanged;
    public event Action<double>? PlayheadSeeked;

    public AudioTimelineControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.UserPaint |
            ControlStyles.ResizeRedraw,
            true);

        BackColor = ModernTheme.DarkCanvas;
        Font = new Font("Segoe UI", 9f, FontStyle.Regular);
        AllowDrop = true;

        _hScroll.Dock = DockStyle.Bottom;
        _hScroll.SmallChange = 40;
        _hScroll.LargeChange = 200;
        _hScroll.Scroll += (_, e) =>
        {
            _scrollX = e.NewValue;
            Invalidate();
        };

        _vScroll.Dock = DockStyle.Right;
        _vScroll.SmallChange = 24;
        _vScroll.LargeChange = LaneHeight;
        _vScroll.Scroll += (_, e) =>
        {
            _scrollY = e.NewValue;
            Invalidate();
        };

        Controls.Add(_hScroll);
        Controls.Add(_vScroll);

        _videoContextMenu.BackColor = ModernTheme.DarkElevated;
        _videoContextMenu.ForeColor = ModernTheme.DarkText;
        _videoContextMenu.ShowImageMargin = false;
        _videoContextMenu.Items.AddRange([
            _miTrimToClick,
            _miTrimEndToClick,
            new ToolStripSeparator(),
            _miTrimToPlayhead,
            _miTrimEndToPlayhead,
            new ToolStripSeparator(),
            _miResetVideoTrim,
            _miRemoveVideo
        ]);
        foreach (ToolStripItem item in _videoContextMenu.Items)
            item.ForeColor = ModernTheme.DarkText;
        _miTrimToClick.Click += (_, _) => ApplyVideoTrim(_project.ReferenceVideoTrimStartSeconds + _videoContextMenuSec);
        _miTrimEndToClick.Click += (_, _) => ApplyVideoTrimEnd(_project.ReferenceVideoTrimStartSeconds + _videoContextMenuSec);
        _miTrimToPlayhead.Click += (_, _) => ApplyVideoTrim(_project.ReferenceVideoTrimStartSeconds + _playheadSeconds);
        _miTrimEndToPlayhead.Click += (_, _) => ApplyVideoTrimEnd(_project.ReferenceVideoTrimStartSeconds + _playheadSeconds);
        _miResetVideoTrim.Click += (_, _) => ApplyVideoTrimReset();
        _miRemoveVideo.Click += (_, _) => VideoRemoveRequested?.Invoke();

        _audioContextMenu.BackColor = ModernTheme.DarkElevated;
        _audioContextMenu.ForeColor = ModernTheme.DarkText;
        _audioContextMenu.ShowImageMargin = false;
        _audioContextMenu.Items.AddRange([
            _miSplitAtClick,
            _miSplitAtPlayhead,
            new ToolStripSeparator(),
            _miCopyAudioTrack,
            _miPasteAudioTrack,
            new ToolStripSeparator(),
            _miSilenceAtClick,
            _miSilenceAtPlayhead,
            new ToolStripSeparator(),
            _miRemoveAudioTrack
        ]);
        foreach (ToolStripItem item in _audioContextMenu.Items)
            item.ForeColor = ModernTheme.DarkText;
        _miSplitAtClick.Click += (_, _) =>
        {
            if (_audioContextTrackId is Guid id)
                TrackSplitRequested?.Invoke(id, _audioContextMenuSec);
        };
        _miSplitAtPlayhead.Click += (_, _) =>
        {
            if (_audioContextTrackId is Guid id)
                TrackSplitRequested?.Invoke(id, _playheadSeconds);
        };
        _miCopyAudioTrack.Click += (_, _) =>
        {
            if (_audioContextTrackId is Guid id)
                TrackCopyRequested?.Invoke(id);
        };
        _miPasteAudioTrack.Click += (_, _) => TrackPasteRequested?.Invoke(_audioContextMenuSec);
        _miSilenceAtClick.Click += (_, _) =>
        {
            if (_audioContextTrackId is Guid id)
                SilenceInsertRequested?.Invoke(id, _audioContextMenuSec);
        };
        _miSilenceAtPlayhead.Click += (_, _) =>
        {
            if (_audioContextTrackId is Guid id)
                SilenceInsertRequested?.Invoke(id, _playheadSeconds);
        };
        _miRemoveAudioTrack.Click += (_, _) =>
        {
            if (_audioContextTrackId is Guid id)
                TrackRemoveRequested?.Invoke(id);
        };
    }

    public void SetVideoThumbnails(List<Bitmap> thumbnails)
    {
        ClearVideoThumbnails();
        _videoThumbnails = thumbnails;
        Invalidate();
    }

    public void ClearVideoThumbnails()
    {
        foreach (Bitmap bmp in _videoThumbnails)
            bmp.Dispose();
        _videoThumbnails.Clear();
    }

    private void ApplyVideoTrim(double newTrimStart)
    {
        if (!_project.HasReferenceVideo) return;
        EditStarting?.Invoke();
        double effectiveEnd = _project.ReferenceVideoEffectiveEnd;
        double maxTrim = Math.Max(0.0, effectiveEnd - 0.1);
        _project.ReferenceVideoTrimStartSeconds = Math.Clamp(newTrimStart, 0.0, maxTrim);
        UpdateScrollBars();
        Invalidate();
        VideoTrimChanged?.Invoke();
    }

    private void ApplyVideoTrimEnd(double newTrimEnd)
    {
        if (!_project.HasReferenceVideo) return;
        EditStarting?.Invoke();
        double minEnd = Math.Min(_project.ReferenceVideoDuration, _project.ReferenceVideoTrimStartSeconds + 0.1);
        double clamped = Math.Clamp(newTrimEnd, minEnd, _project.ReferenceVideoDuration);
        _project.ReferenceVideoTrimEndSeconds = clamped >= _project.ReferenceVideoDuration - 0.02 ? 0.0 : clamped;
        if (_playheadSeconds > _project.ReferenceVideoVisibleDuration)
            _playheadSeconds = _project.ReferenceVideoVisibleDuration;
        UpdateScrollBars();
        Invalidate();
        VideoTrimChanged?.Invoke();
    }

    private void ApplyVideoTrimReset()
    {
        if (!_project.HasReferenceVideo) return;
        EditStarting?.Invoke();
        _project.ReferenceVideoTrimStartSeconds = 0.0;
        _project.ReferenceVideoTrimEndSeconds = 0.0;
        UpdateScrollBars();
        Invalidate();
        VideoTrimChanged?.Invoke();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearVideoThumbnails();
            _videoContextMenu.Dispose();
            _audioContextMenu.Dispose();
            _fontBold.Dispose();
            _fontSmall.Dispose();
            _fontSmallBold.Dispose();
            _fontVideoTitle.Dispose();
            _fontHint.Dispose();
            _fontCloseBtn.Dispose();
        }
        base.Dispose(disposing);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public AudioProject Project
    {
        get => _project;
        set
        {
            _project = value;
            UpdateScrollBars();
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Guid? SelectedTrackId
    {
        get => _selectedTrackId;
        set
        {
            if (_selectedTrackId != value)
            {
                _selectedTrackId = value;
                Invalidate();
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double PixelsPerSecond
    {
        get => _pixelsPerSecond;
        set
        {
            _pixelsPerSecond = Math.Clamp(value, 10.0, 240.0);
            UpdateScrollBars();
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double PlayheadSeconds
    {
        get => _playheadSeconds;
        set
        {
            double clamped = Math.Max(0, value);
            if (Math.Abs(_playheadSeconds - clamped) > 0.001)
            {
                _playheadSeconds = clamped;
                Invalidate();
            }
        }
    }

    public void RefreshTimeline()
    {
        UpdateScrollBars();
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScrollBars();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!Focused && CanFocus)
            Focus();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if ((ModifierKeys & Keys.Control) == Keys.Control)
        {
            double anchorTime = XToTime(Math.Max(HeaderWidth, e.X));
            double factor = e.Delta > 0 ? 1.25 : 1.0 / 1.25;
            double nextPps = Math.Clamp(_pixelsPerSecond * factor, 10.0, 240.0);
            if (Math.Abs(nextPps - _pixelsPerSecond) > 0.01)
            {
                _pixelsPerSecond = nextPps;
                double anchorPx = Math.Max(HeaderWidth, e.X) - HeaderWidth;
                _scrollX = Math.Max(0.0, anchorTime * _pixelsPerSecond - anchorPx);
                UpdateScrollBars();
                Invalidate();
            }
            return;
        }

        if (_vScroll.Visible)
        {
            int next = Math.Clamp(_vScroll.Value - Math.Sign(e.Delta) * 34, 0, Math.Max(0, _vScroll.Maximum - _vScroll.LargeChange + 1));
            _vScroll.Value = next;
            _scrollY = next;
            Invalidate();
        }
    }

    private Rectangle TimelineContentRect => new(
        HeaderWidth,
        LanesTop,
        Math.Max(1, Width - HeaderWidth - (_vScroll.Visible ? _vScroll.Width : 0)),
        Math.Max(1, Height - LanesTop - (_hScroll.Visible ? _hScroll.Height : 0)));

    private void UpdateScrollBars()
    {
        int contentW = Math.Max(1, Width - HeaderWidth - (_vScroll.Visible ? _vScroll.Width : 0));
        int contentH = Math.Max(1, Height - LanesTop - (_hScroll.Visible ? _hScroll.Height : 0));

        double totalSec = Math.Max(10.0, _project.TotalDuration + 5.0);
        int totalPxW = (int)Math.Ceiling(totalSec * _pixelsPerSecond);
        bool needH = totalPxW > contentW;
        _hScroll.Visible = needH;
        if (needH)
        {
            _hScroll.Maximum = totalPxW;
            _hScroll.LargeChange = Math.Max(1, contentW);
            _scrollX = Math.Clamp(_scrollX, 0, Math.Max(0, totalPxW - contentW));
            _hScroll.Value = (int)_scrollX;
        }
        else
        {
            _scrollX = 0;
        }

        int totalPxH = _project.GetLaneCount() * LaneHeight;
        bool needV = totalPxH > contentH;
        _vScroll.Visible = needV;
        if (needV)
        {
            _vScroll.Maximum = totalPxH;
            _vScroll.LargeChange = Math.Max(1, contentH);
            _scrollY = Math.Clamp(_scrollY, 0, Math.Max(0, totalPxH - contentH));
            _vScroll.Value = _scrollY;
        }
        else
        {
            _scrollY = 0;
        }
    }

    private int TimeToX(double seconds) => HeaderWidth + (int)Math.Round(seconds * _pixelsPerSecond - _scrollX);
    private double XToTime(int x) => Math.Max(0.0, (x - HeaderWidth + _scrollX) / _pixelsPerSecond);

    private Rectangle GetTrackHeaderRect(int index)
    {
        int y = LanesTop + index * LaneHeight - _scrollY;
        return new Rectangle(0, y, HeaderWidth, LaneHeight);
    }

    private Rectangle GetVideoRemoveButtonRect()
    {
        return new Rectangle(HeaderWidth - 34, RulerHeight + (VideoLaneHeightConst - 22) / 2, 24, 22);
    }

    private (Rectangle MuteBtn, Rectangle SoloBtn, Rectangle DelBtn, Rectangle VolTrack) GetHeaderButtons(Rectangle hdr)
    {
        int btnY = hdr.Bottom - 26;
        var mute = new Rectangle(hdr.X + 10, btnY, 24, 20);
        var solo = new Rectangle(hdr.X + 38, btnY, 24, 20);
        var del = new Rectangle(hdr.Right - 32, hdr.Y + 8, 22, 22);
        var volTrack = new Rectangle(hdr.X + 70, btnY + 3, 118, 14);
        return (mute, solo, del, volTrack);
    }

    private Rectangle GetClipRect(AudioTrack track, int index)
    {
        int y = LanesTop + index * LaneHeight - _scrollY + ClipPaddingY;
        int x1 = TimeToX(track.OffsetSeconds);
        int x2 = TimeToX(track.TimelineEnd);
        int w = Math.Max(12, x2 - x1);
        return new Rectangle(x1, y, w, LaneHeight - ClipPaddingY * 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        Rectangle content = TimelineContentRect;

        // Studio Dark Background
        g.Clear(ModernTheme.DarkCanvas);

        // Ruler background
        using (var rulerBrush = new SolidBrush(ModernTheme.DarkSurface))
            g.FillRectangle(rulerBrush, 0, 0, Width, RulerHeight);

        using (var borderPen = new Pen(ModernTheme.DarkBorder))
        {
            g.DrawLine(borderPen, 0, RulerHeight - 1, Width, RulerHeight - 1);
            g.DrawLine(borderPen, HeaderWidth - 1, 0, HeaderWidth - 1, Height);
        }

        // Corner title
        TextRenderer.DrawText(
            g,
            "트랙 목록",
            _fontBold,
            new Rectangle(12, 0, HeaderWidth - 16, RulerHeight),
            ModernTheme.DarkTextSub,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

        // Draw time ruler ticks
        DrawRuler(g, content);

        // Draw optional reference video lane directly below ruler
        if (_project.HasReferenceVideo)
            DrawReferenceVideoLane(g, content);

        if (_project.Tracks.Count == 0 && _project.GetLaneCount() == 0)
        {
            TextRenderer.DrawText(
                g,
                "여기에 음악 / 동영상 파일을 드래그 앤 드롭하거나\r\n상단의 [+ 트랙 추가] 버튼을 클릭해 시작하세요",
                _fontHint,
                content,
                ModernTheme.DarkTextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            int phXEmpty = TimeToX(_playheadSeconds);
            if (_project.HasReferenceVideo && phXEmpty >= HeaderWidth && phXEmpty <= content.Right)
            {
                using var phPen = new Pen(ModernTheme.AccentRose, 2f);
                g.DrawLine(phPen, phXEmpty, RulerHeight, phXEmpty, Height - (_hScroll.Visible ? _hScroll.Height : 0));
            }
            return;
        }

        // Clip region for lanes & headers
        Region oldClip = g.Clip;
        var lanesArea = new Rectangle(0, LanesTop, Width - (_vScroll.Visible ? _vScroll.Width : 0), content.Height);
        g.SetClip(lanesArea);

        bool anySolo = _project.Tracks.Any(t => t.IsSolo && !t.IsSilence && !t.IsMissingFile);
        int laneCount = _project.GetLaneCount();

        for (int lane = 0; lane < laneCount; lane++)
        {
            List<AudioTrack> laneTracks = _project.GetTracksInLane(lane);
            int y = LanesTop + lane * LaneHeight - _scrollY;
            if (y + LaneHeight < LanesTop || y > lanesArea.Bottom) continue;

            if (laneTracks.Count == 0)
            {
                Color emptyBg = lane % 2 == 0 ? Color.FromArgb(16, 19, 27) : Color.FromArgb(19, 22, 31);
                using (var lb = new SolidBrush(emptyBg))
                    g.FillRectangle(lb, HeaderWidth, y, content.Width, LaneHeight);
                using (var gridPen = new Pen(Color.FromArgb(35, 41, 56)))
                    g.DrawLine(gridPen, 0, y + LaneHeight - 1, lanesArea.Right, y + LaneHeight - 1);

                Rectangle emptyHdr = GetTrackHeaderRect(lane);
                using (var hbg = new SolidBrush(ModernTheme.DarkSurface))
                    g.FillRectangle(hbg, emptyHdr.X, emptyHdr.Y, emptyHdr.Width - 1, emptyHdr.Height - 1);
                using (var stripe = new SolidBrush(Color.FromArgb(71, 85, 105)))
                    g.FillRectangle(stripe, emptyHdr.X, emptyHdr.Y, 4, emptyHdr.Height - 1);
                TextRenderer.DrawText(g, $"{lane + 1}. 빈 트랙", _fontBold,
                    new Rectangle(emptyHdr.X + 10, emptyHdr.Y + 8, emptyHdr.Width - 48, 22),
                    ModernTheme.DarkTextMuted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                var (_, _, emptyDelRect, _) = GetHeaderButtons(emptyHdr);
                DrawMiniButton(g, emptyDelRect, "×", ModernTheme.DarkTextMuted);

                TextRenderer.DrawText(g, "파형 클립을 여기로 드래그해 놓을 수 있습니다", _fontSmall,
                    new Rectangle(HeaderWidth + 16, y, Math.Max(100, content.Width - 24), LaneHeight),
                    Color.FromArgb(71, 85, 105), TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                continue;
            }

            bool laneHasSelected = laneTracks.Any(t => t.Id == _selectedTrackId);
            AudioTrack headerTrack = laneTracks.FirstOrDefault(t => t.Id == _selectedTrackId && !t.IsSilence)
                ?? laneTracks.FirstOrDefault(t => !t.IsSilence)
                ?? laneTracks[0];

            // Lane background
            Color laneBg = laneHasSelected
                ? Color.FromArgb(26, 35, 54)
                : (lane % 2 == 0 ? Color.FromArgb(18, 21, 30) : Color.FromArgb(21, 25, 35));
            using (var lb = new SolidBrush(laneBg))
                g.FillRectangle(lb, HeaderWidth, y, content.Width, LaneHeight);

            using (var gridPen = new Pen(Color.FromArgb(35, 41, 56)))
                g.DrawLine(gridPen, 0, y + LaneHeight - 1, lanesArea.Right, y + LaneHeight - 1);

            // Draw all clips in this lane first (unselected first, selected on top so overlaps look clean)
            var prevClip = g.Clip;
            g.SetClip(new Rectangle(HeaderWidth, y, content.Width, LaneHeight));
            foreach (AudioTrack clipTrack in laneTracks.Where(t => t.Id != _selectedTrackId))
            {
                bool isAudible = !clipTrack.IsMissingFile && (anySolo ? clipTrack.IsSolo : !clipTrack.IsMuted);
                DrawTrackClip(g, clipTrack, lane, isSelected: false, isAudible);
            }
            foreach (AudioTrack clipTrack in laneTracks.Where(t => t.Id == _selectedTrackId))
            {
                bool isAudible = !clipTrack.IsMissingFile && (anySolo ? clipTrack.IsSolo : !clipTrack.IsMuted);
                DrawTrackClip(g, clipTrack, lane, isSelected: true, isAudible);
            }
            g.Clip = prevClip;

            // Draw left track header LAST so it always stays on top when scrolling horizontally
            DrawTrackHeader(g, headerTrack, lane, laneHasSelected, laneTracks.Count);
        }

        // Playhead vertical line
        int phX = TimeToX(_playheadSeconds);
        if (phX >= HeaderWidth && phX <= content.Right)
        {
            using var phPen = new Pen(ModernTheme.AccentRose, 2f);
            g.DrawLine(phPen, phX, RulerHeight, phX, lanesArea.Bottom);
        }

        // Drop insertion indicator when dragging a track up/down to reorder
        if (_dropTargetIndex >= 0 && _dropTargetIndex != _dragTrackIndex && _dragTrackIndex >= 0)
        {
            int insertLineIndex = _dropTargetIndex > _dragTrackIndex ? _dropTargetIndex + 1 : _dropTargetIndex;
            int dy = LanesTop + insertLineIndex * LaneHeight - _scrollY;
            using var dropPen = new Pen(Color.FromArgb(56, 189, 248), 3f);
            g.DrawLine(dropPen, 0, dy, lanesArea.Right, dy);
            using var dotBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
            g.FillEllipse(dotBrush, 4, dy - 4, 8, 8);
        }

        g.Clip = oldClip;

        // Playhead handle on ruler
        if (phX >= HeaderWidth - 6 && phX <= content.Right + 6)
        {
            Point[] tri =
            [
                new(phX - 6, 4),
                new(phX + 6, 4),
                new(phX + 6, 15),
                new(phX, 24),
                new(phX - 6, 15)
            ];
            using var triBrush = new SolidBrush(ModernTheme.AccentRose);
            g.FillPolygon(triBrush, tri);
        }
    }

    private void DrawRuler(Graphics g, Rectangle content)
    {
        double stepSec = _pixelsPerSecond switch
        {
            >= 140 => 0.5,
            >= 70 => 1.0,
            >= 35 => 2.0,
            >= 18 => 5.0,
            _ => 10.0
        };

        double startSec = Math.Max(0, Math.Floor(XToTime(HeaderWidth) / stepSec) * stepSec);
        double endSec = XToTime(content.Right) + stepSec;

        using var tickPen = new Pen(Color.FromArgb(80, 92, 118));
        using var subTickPen = new Pen(Color.FromArgb(46, 53, 72));

        Region oldClip = g.Clip;
        g.SetClip(new Rectangle(HeaderWidth, 0, content.Width, RulerHeight));

        for (double t = startSec; t <= endSec; t += stepSec)
        {
            int x = TimeToX(t);
            g.DrawLine(tickPen, x, RulerHeight - 10, x, RulerHeight - 1);

            string label = stepSec < 1.0 ? AudioEditorService.FormatTime(t) : TimeSpan.FromSeconds(t).ToString(@"mm\:ss");
            if (x + 3 >= HeaderWidth)
                TextRenderer.DrawText(g, label, _fontSmall, new Point(x + 3, 4), ModernTheme.DarkTextSub);

            int subX = TimeToX(t + stepSec / 2.0);
            g.DrawLine(subTickPen, subX, RulerHeight - 5, subX, RulerHeight - 1);
        }

        g.Clip = oldClip;
    }

    private void DrawReferenceVideoLane(Graphics g, Rectangle content)
    {
        int y = RulerHeight;
        int h = VideoLaneHeightConst;

        using (var hdrBg = new SolidBrush(Color.FromArgb(30, 24, 48)))
            g.FillRectangle(hdrBg, 0, y, HeaderWidth - 1, h - 1);
        using (var stripe = new SolidBrush(ModernTheme.AccentViolet))
            g.FillRectangle(stripe, 0, y, 4, h - 1);
        using (var laneBg = new SolidBrush(Color.FromArgb(20, 17, 32)))
            g.FillRectangle(laneBg, HeaderWidth, y, content.Width, h - 1);
        using (var border = new Pen(Color.FromArgb(76, 48, 128)))
            g.DrawLine(border, 0, y + h - 1, Width, y + h - 1);

        string fileName = Path.GetFileName(_project.ReferenceVideoPath ?? "");
        TextRenderer.DrawText(
            g,
            $"🎬 {fileName}",
            _fontVideoTitle,
            new Rectangle(10, y + 4, HeaderWidth - 46, h - 8),
            Color.FromArgb(196, 181, 253),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        DrawMiniButton(g, GetVideoRemoveButtonRect(), "×", Color.FromArgb(167, 139, 250));

        // Video bar
        Region oldClip = g.Clip;
        g.SetClip(new Rectangle(HeaderWidth, y, content.Width, h));
        int x1 = TimeToX(0);
        double visDur = Math.Max(0.2, _project.ReferenceVideoVisibleDuration);
        int x2 = TimeToX(visDur);
        var bar = new Rectangle(x1, y + 4, Math.Max(14, x2 - x1), h - 8);
        using (var path = CreateRoundedRect(bar, 5))
        {
            using (var fb = new SolidBrush(Color.FromArgb(40, 109, 40, 217)))
                g.FillPath(fb, path);

            // Filmstrip thumbnails inside video bar (aligned with trim start)
            if (_videoThumbnails.Count > 0 && _project.ReferenceVideoDuration > 0.1 && bar.Width > 16)
            {
                Region prevInner = g.Clip;
                var prevInterp = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.Low;
                g.SetClip(path, CombineMode.Intersect);
                int thumbW = Math.Max(36, (int)Math.Round(bar.Height * 16.0 / 9.0));
                int startX = Math.Max(HeaderWidth, bar.Left);
                int endX = Math.Min(content.Right, bar.Right);
                int drawX = bar.Left + ((startX - bar.Left) / thumbW) * thumbW;
                for (int tx = drawX; tx < endX; tx += thumbW)
                {
                    double timelineSec = XToTime(tx + thumbW / 2);
                    double videoSec = timelineSec + _project.ReferenceVideoTrimStartSeconds;
                    double frac = Math.Clamp(videoSec / _project.ReferenceVideoDuration, 0.0, 1.0);
                    int idx = Math.Clamp((int)(frac * (_videoThumbnails.Count - 1)), 0, _videoThumbnails.Count - 1);
                    g.DrawImage(_videoThumbnails[idx], new Rectangle(tx, bar.Top, thumbW, bar.Height));
                }
                // Subtle translucent tint for readability
                using var tint = new SolidBrush(Color.FromArgb(65, 15, 23, 42));
                g.FillRectangle(tint, Math.Max(HeaderWidth, bar.Left), bar.Top, Math.Max(0, endX - Math.Max(HeaderWidth, bar.Left)), bar.Height);
                g.InterpolationMode = prevInterp;
                g.Clip = prevInner;
            }

            using (var bp = new Pen(Color.FromArgb(124, 58, 237), 1.4f))
                g.DrawPath(bp, path);
        }
        // Left trim handle
        using (var handleBrush = new SolidBrush(Color.FromArgb(220, 167, 139, 250)))
            g.FillRectangle(handleBrush, bar.Left + 2, bar.Top + 5, 3, Math.Max(6, bar.Height - 10));

        if (bar.Width > 80)
        {
            bool hasStartTrim = _project.ReferenceVideoTrimStartSeconds > 0.01;
            bool hasEndTrim = _project.ReferenceVideoTrimEndSeconds > 0.01 && _project.ReferenceVideoTrimEndSeconds < _project.ReferenceVideoDuration - 0.05;
            string trimHint = (hasStartTrim || hasEndTrim)
                ? $"영상 ({AudioEditorService.FormatTime(visDur)}) · 앞 {(_project.ReferenceVideoTrimStartSeconds):0.0}s / 끝 {(hasEndTrim ? _project.ReferenceVideoTrimEndSeconds : _project.ReferenceVideoDuration):0.0}s (우클릭: 자르기)"
                : $"참조 영상 ({AudioEditorService.FormatTime(visDur)}) · 우클릭: 자르기";
            Color textColor = _videoThumbnails.Count > 0 ? Color.White : Color.FromArgb(76, 29, 149);
            TextRenderer.DrawText(
                g,
                trimHint,
                _fontSmallBold,
                new Rectangle(bar.Left + 10, bar.Top + 2, bar.Width - 18, 18),
                textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        g.Clip = oldClip;
    }

    private void DrawTrackHeader(Graphics g, AudioTrack track, int index, bool isSelected, int clipCount = 1)
    {
        Rectangle hdr = GetTrackHeaderRect(index);
        Color accent = TrackPalette[index % TrackPalette.Length];

        using (var bg = new SolidBrush(isSelected ? Color.FromArgb(28, 36, 54) : ModernTheme.DarkSurface))
            g.FillRectangle(bg, hdr.X, hdr.Y, hdr.Width - 1, hdr.Height - 1);

        // Left color stripe
        Color silenceColor = Color.FromArgb(100, 116, 139);
        using (var stripe = new SolidBrush(track.IsMissingFile ? ModernTheme.AccentRose : (track.IsSilence ? silenceColor : accent)))
            g.FillRectangle(stripe, hdr.X, hdr.Y, 4, hdr.Height - 1);

        // Track title
        string title = clipCount > 1
            ? $"{index + 1}. {track.DisplayName} ({clipCount})"
            : $"{index + 1}. {track.DisplayName}";
        TextRenderer.DrawText(
            g,
            title,
            _fontBold,
            new Rectangle(hdr.X + 10, hdr.Y + 8, hdr.Width - 48, 22),
            track.IsMissingFile ? Color.FromArgb(248, 113, 113) : ModernTheme.DarkText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        // Volume caption + duration
        var (muteRect, soloRect, delRect, volTrack) = GetHeaderButtons(hdr);
        string sub = track.IsMissingFile ? "파일 없음" : $"{Math.Round(track.Volume * 100)}%";
        TextRenderer.DrawText(
            g,
            sub,
            _fontSmall,
            new Rectangle(volTrack.Right + 4, hdr.Bottom - 26, hdr.Right - volTrack.Right - 10, 20),
            track.IsMissingFile ? Color.FromArgb(248, 113, 113) : ModernTheme.DarkTextSub,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        // Mini duration text under track title
        TextRenderer.DrawText(
            g,
            $"길이 {AudioEditorService.FormatTime(track.ClipDuration)}  ·  시작 {AudioEditorService.FormatTime(track.OffsetSeconds)}",
            _fontSmall,
            new Rectangle(hdr.X + 10, hdr.Y + 28, hdr.Width - 44, 16),
            ModernTheme.DarkTextMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        // Inline volume slider bar
        int barY = volTrack.Top + volTrack.Height / 2 - 2;
        using (var bgTrack = new SolidBrush(Color.FromArgb(46, 53, 72)))
            g.FillRectangle(bgTrack, volTrack.Left, barY, volTrack.Width, 4);
        double volFrac = Math.Clamp(track.Volume / 2.0, 0.0, 1.0);
        int knobX = volTrack.Left + (int)Math.Round(volFrac * volTrack.Width);
        using (var fillTrack = new SolidBrush(track.IsMuted ? ModernTheme.DarkTextMuted : accent))
            g.FillRectangle(fillTrack, volTrack.Left, barY, Math.Max(0, knobX - volTrack.Left), 4);
        using (var knobBrush = new SolidBrush(track.IsMuted ? ModernTheme.DarkTextSub : Color.White))
            g.FillEllipse(knobBrush, knobX - 5, barY - 3, 10, 10);

        // M, S, × buttons
        DrawMiniToggleButton(g, muteRect, "M", track.IsMuted, ModernTheme.AccentRose);
        DrawMiniToggleButton(g, soloRect, "S", track.IsSolo, ModernTheme.AccentAmber);
        DrawMiniButton(g, delRect, "×", ModernTheme.DarkTextMuted);
    }

    private void DrawMiniToggleButton(Graphics g, Rectangle rect, string text, bool active, Color activeColor)
    {
        Color bg = active ? activeColor : ModernTheme.DarkElevated;
        Color fg = active ? Color.White : ModernTheme.DarkTextSub;
        using (var path = CreateRoundedRect(rect, 4))
        using (var b = new SolidBrush(bg))
        {
            g.FillPath(b, path);
        }
        TextRenderer.DrawText(g, text, _fontSmallBold, rect, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawMiniButton(Graphics g, Rectangle rect, string text, Color fg)
    {
        TextRenderer.DrawText(g, text, _fontCloseBtn, rect, fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void DrawTrackClip(Graphics g, AudioTrack track, int index, bool isSelected, bool isAudible)
    {
        Rectangle clip = GetClipRect(track, index);
        Color baseColor = track.IsMissingFile
            ? Color.FromArgb(220, 38, 38)
            : track.IsSilence
                ? Color.FromArgb(100, 116, 139)
                : TrackPalette[index % TrackPalette.Length];

        Color fill = isAudible
            ? Color.FromArgb(isSelected ? 78 : 54, baseColor)
            : Color.FromArgb(26, 100, 116, 139);
        Color border = isAudible
            ? (isSelected ? baseColor : Color.FromArgb(170, baseColor))
            : Color.FromArgb(71, 85, 105);

        using (var path = CreateRoundedRect(clip, 7))
        {
            using (var fb = new SolidBrush(fill))
                g.FillPath(fb, path);

            // Draw waveform inside clipped path
            if (track.WaveformPeaks.Length > 0 && track.SourceDuration > 0.01 && clip.Width > 8)
            {
                Region prev = g.Clip;
                g.SetClip(path, CombineMode.Intersect);
                DrawWaveform(g, track, clip, isAudible ? Color.FromArgb(215, baseColor) : Color.FromArgb(100, 148, 163, 184));

                // Draw curved fade-in / fade-out overlays (quarter-sine equal-power curve matching FFmpeg curve=qsin)
                double clipDur = Math.Max(0.01, track.ClipDuration);
                if (track.FadeInSeconds >= 0.02)
                {
                    int fadeW = (int)Math.Round(Math.Min(1.0, track.FadeInSeconds / clipDur) * clip.Width);
                    if (fadeW > 2)
                    {
                        const int steps = 16;
                        var curvePts = new PointF[steps + 1];
                        var shadePts = new PointF[steps + 2];
                        shadePts[0] = new PointF(clip.Left, clip.Top);
                        for (int s = 0; s <= steps; s++)
                        {
                            double t = (double)s / steps;
                            double gain = Math.Sin(t * Math.PI * 0.5);
                            float px = clip.Left + (float)(t * fadeW);
                            float py = clip.Bottom - (float)(gain * clip.Height);
                            curvePts[s] = new PointF(px, py);
                            shadePts[s + 1] = new PointF(px, py);
                        }
                        using var shade = new SolidBrush(Color.FromArgb(65, 15, 23, 42));
                        using var linePen = new Pen(baseColor, 1.8f);
                        g.FillPolygon(shade, shadePts);
                        g.DrawLines(linePen, curvePts);
                    }
                }

                if (track.FadeOutSeconds >= 0.02)
                {
                    int fadeW = (int)Math.Round(Math.Min(1.0, track.FadeOutSeconds / clipDur) * clip.Width);
                    if (fadeW > 2)
                    {
                        const int steps = 16;
                        var curvePts = new PointF[steps + 1];
                        var shadePts = new PointF[steps + 2];
                        shadePts[0] = new PointF(clip.Right, clip.Top);
                        for (int s = 0; s <= steps; s++)
                        {
                            double t = (double)s / steps;
                            double gain = Math.Cos(t * Math.PI * 0.5);
                            float px = (clip.Right - fadeW) + (float)(t * fadeW);
                            float py = clip.Bottom - (float)(gain * clip.Height);
                            curvePts[s] = new PointF(px, py);
                            shadePts[s + 1] = new PointF(px, py);
                        }
                        using var shade = new SolidBrush(Color.FromArgb(65, 15, 23, 42));
                        using var linePen = new Pen(baseColor, 1.8f);
                        g.FillPolygon(shade, shadePts);
                        g.DrawLines(linePen, curvePts);
                    }
                }

                g.Clip = prev;
            }

            using var bp = new Pen(border, isSelected ? 2f : 1.2f);
            g.DrawPath(bp, path);
        }

        // Trim handles (subtle side bars)
        if (clip.Width > 22)
        {
            using var handleBrush = new SolidBrush(Color.FromArgb(isSelected ? 190 : 100, border));
            g.FillRectangle(handleBrush, clip.Left + 2, clip.Top + 12, 3, Math.Max(6, clip.Height - 24));
            g.FillRectangle(handleBrush, clip.Right - 5, clip.Top + 12, 3, Math.Max(6, clip.Height - 24));
        }

        // Clip caption (clamped to >= HeaderWidth because GDI TextRenderer ignores GDI+ SetClip)
        if (clip.Width > 54)
        {
            int capLeft = Math.Max(HeaderWidth + 4, clip.Left + 8);
            int capRight = clip.Right - 8;
            if (capRight > capLeft + 16)
            {
                string label = track.DisplayName;
                TextRenderer.DrawText(
                    g,
                    label,
                    _fontSmallBold,
                    new Rectangle(capLeft, clip.Top + 3, capRight - capLeft, 16),
                    ModernTheme.DarkText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }
    }

    private void DrawWaveform(Graphics g, AudioTrack track, Rectangle clip, Color color)
    {
        float[] peaks = track.WaveformPeaks;
        double startRatio = Math.Clamp(track.TrimStartSeconds / track.SourceDuration, 0, 1);
        double endRatio = Math.Clamp((track.TrimEndSeconds > 0 ? track.TrimEndSeconds : track.SourceDuration) / track.SourceDuration, startRatio, 1);
        int midY = clip.Top + clip.Height / 2;
        float maxHalfH = Math.Max(4f, (clip.Height - 10) / 2f * (float)Math.Clamp(track.Volume, 0.15, 1.3));

        // Only iterate over the visible horizontal span for fast drag/zoom
        int visLeft = Math.Max(HeaderWidth, clip.Left + 2);
        int visRight = Math.Min(Width, clip.Right - 2);
        if (visRight <= visLeft) return;

        if (track.IsSilence)
        {
            using var flatPen = new Pen(Color.FromArgb(200, 148, 163, 184), 2f);
            g.DrawLine(flatPen, visLeft, midY, visRight, midY);
            return;
        }

        var oldSmoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.None;
        using var pen = new Pen(color, 1.5f);
        const int step = 3;
        int startX = clip.Left + 2 + ((visLeft - (clip.Left + 2)) / step) * step;
        double invClipW = 1.0 / Math.Max(1, clip.Width);
        double spanRatio = endRatio - startRatio;
        int maxIdx = peaks.Length - 1;

        for (int x = startX; x < visRight; x += step)
        {
            double frac = (x - clip.Left) * invClipW;
            double srcFrac = startRatio + frac * spanRatio;
            int idx = Math.Clamp((int)(srcFrac * maxIdx), 0, maxIdx);
            int h = Math.Max(2, (int)(peaks[idx] * maxHalfH));
            g.DrawLine(pen, x, midY - h, x, midY + h);
        }
        g.SmoothingMode = oldSmoothing;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();

        // Right-click on reference video lane opens trim context menu
        if (e.Button == MouseButtons.Right && _project.HasReferenceVideo && e.Y >= RulerHeight && e.Y < LanesTop && e.X >= HeaderWidth)
        {
            _videoContextMenuSec = Math.Clamp(XToTime(e.X), 0.0, Math.Max(0.0, _project.ReferenceVideoVisibleDuration));
            _miTrimToClick.Text = $"이 위치({AudioEditorService.FormatTime(_videoContextMenuSec)})까지 앞부분 자르기";
            _miTrimEndToClick.Text = $"이 위치({AudioEditorService.FormatTime(_videoContextMenuSec)})부터 뒷부분 삭제";
            _miTrimToPlayhead.Text = $"플레이헤드 위치({AudioEditorService.FormatTime(_playheadSeconds)})까지 앞부분 자르기";
            _miTrimEndToPlayhead.Text = $"플레이헤드 위치({AudioEditorService.FormatTime(_playheadSeconds)})부터 뒷부분 삭제";
            bool hasTrim = _project.ReferenceVideoTrimStartSeconds > 0.01 ||
                           (_project.ReferenceVideoTrimEndSeconds > 0.01 && _project.ReferenceVideoTrimEndSeconds < _project.ReferenceVideoDuration - 0.05);
            _miResetVideoTrim.Enabled = hasTrim;
            _videoContextMenu.Show(this, e.Location);
            return;
        }

        // Right-click on audio track lane opens copy/paste/silence/delete context menu
        if (e.Button == MouseButtons.Right && e.Y >= LanesTop && e.X >= HeaderWidth)
        {
            int rLane = (e.Y - LanesTop + _scrollY) / LaneHeight;
            int laneCount = _project.GetLaneCount();
            if (rLane >= 0 && rLane < laneCount)
            {
                List<AudioTrack> laneTracks = _project.GetTracksInLane(rLane);
                AudioTrack? hitTrack = FindTopClipAtPoint(laneTracks, rLane, e.Location) ?? laneTracks.FirstOrDefault();
                if (hitTrack is not null)
                {
                    SelectTrack(hitTrack.Id);
                    _audioContextTrackId = hitTrack.Id;
                    _audioContextMenuSec = Math.Max(0.0, XToTime(e.X));
                    _miSplitAtClick.Text = $"이 위치({AudioEditorService.FormatTime(_audioContextMenuSec)})에서 자르기(분리)";
                    _miSplitAtPlayhead.Text = $"플레이헤드 위치({AudioEditorService.FormatTime(_playheadSeconds)})에서 자르기(분리)";
                    _miSplitAtClick.Enabled = _audioContextMenuSec > hitTrack.OffsetSeconds + 0.05 && _audioContextMenuSec < hitTrack.TimelineEnd - 0.05;
                    _miSplitAtPlayhead.Enabled = _playheadSeconds > hitTrack.OffsetSeconds + 0.05 && _playheadSeconds < hitTrack.TimelineEnd - 0.05;
                    _miSilenceAtClick.Text = $"이 위치({AudioEditorService.FormatTime(_audioContextMenuSec)})에 무음 넣기...";
                    _miSilenceAtPlayhead.Text = $"플레이헤드 위치({AudioEditorService.FormatTime(_playheadSeconds)})에 무음 넣기...";
                    _audioContextMenu.Show(this, e.Location);
                    return;
                }
            }
        }

        if (e.Button != MouseButtons.Left) return;

        // Ruler click -> seek playhead
        if (e.Y < RulerHeight && e.X >= HeaderWidth)
        {
            _dragMode = DragMode.ScrubPlayhead;
            double sec = XToTime(e.X);
            PlayheadSeconds = sec;
            PlayheadSeeked?.Invoke(sec);
            return;
        }

        // Reference video lane interaction
        if (_project.HasReferenceVideo && e.Y >= RulerHeight && e.Y < LanesTop)
        {
            if (e.X < HeaderWidth && GetVideoRemoveButtonRect().Contains(e.Location))
            {
                VideoRemoveRequested?.Invoke();
                return;
            }
            if (e.X >= HeaderWidth)
            {
                int vx1 = TimeToX(0);
                if (e.X >= vx1 && e.X <= vx1 + TrimHandleWidth)
                {
                    EditStarting?.Invoke();
                    _dragMode = DragMode.VideoTrimStart;
                    _dragStartMouseX = e.X;
                    _dragOrigTrimStart = _project.ReferenceVideoTrimStartSeconds;
                    return;
                }
                _dragMode = DragMode.ScrubPlayhead;
                double sec = XToTime(e.X);
                PlayheadSeconds = sec;
                PlayheadSeeked?.Invoke(sec);
                return;
            }
            return;
        }

        int laneIdx = (e.Y - LanesTop + _scrollY) / LaneHeight;
        int totalLanes = _project.GetLaneCount();
        if (e.Y < LanesTop || laneIdx < 0 || laneIdx >= totalLanes)
            return;

        List<AudioTrack> laneItems = _project.GetTracksInLane(laneIdx);
        if (laneItems.Count == 0)
        {
            if (e.X < HeaderWidth)
            {
                Rectangle emptyHdr = GetTrackHeaderRect(laneIdx);
                var (_, _, emptyDel, _) = GetHeaderButtons(emptyHdr);
                if (emptyDel.Contains(e.Location))
                {
                    EditStarting?.Invoke();
                    _project.RemoveEmptyLane(laneIdx);
                    UpdateScrollBars();
                    Invalidate();
                    TrackModified?.Invoke();
                }
            }
            return;
        }

        AudioTrack track = laneItems.FirstOrDefault(t => t.Id == _selectedTrackId && !t.IsSilence)
            ?? laneItems.FirstOrDefault(t => !t.IsSilence)
            ?? laneItems[0];

        // Header button & inline volume slider clicks (applies to lane)
        if (e.X < HeaderWidth)
        {
            Rectangle hdr = GetTrackHeaderRect(laneIdx);
            var (muteRect, soloRect, delRect, volTrack) = GetHeaderButtons(hdr);

            if (muteRect.Contains(e.Location))
            {
                EditStarting?.Invoke();
                bool nextMute = !track.IsMuted;
                foreach (AudioTrack lt in laneItems) lt.IsMuted = nextMute;
                TrackModified?.Invoke();
                Invalidate();
                return;
            }
            if (soloRect.Contains(e.Location))
            {
                EditStarting?.Invoke();
                bool nextSolo = !track.IsSolo;
                foreach (AudioTrack lt in laneItems) lt.IsSolo = nextSolo;
                TrackModified?.Invoke();
                Invalidate();
                return;
            }
            if (delRect.Contains(e.Location))
            {
                TrackRemoveRequested?.Invoke(track.Id);
                return;
            }
            if (volTrack.Contains(e.Location) || new Rectangle(volTrack.X - 4, volTrack.Y - 4, volTrack.Width + 8, volTrack.Height + 8).Contains(e.Location))
            {
                EditStarting?.Invoke();
                SelectTrack(track.Id);
                _dragMode = DragMode.TrackVolume;
                _dragTrackIndex = _project.Tracks.IndexOf(track);
                UpdateTrackVolumeFromMouse(track, volTrack, e.X);
                return;
            }

            SelectTrack(track.Id);
            return;
        }

        // Clip interactions (hit-test overlapping clips in reverse draw order: selected clip on top)
        AudioTrack? hitClip = FindTopClipAtPoint(laneItems, laneIdx, e.Location);
        if (hitClip is not null)
        {
            track = hitClip;
            SelectTrack(track.Id);
            Rectangle clip = GetClipRect(track, laneIdx);
            EditStarting?.Invoke();
            _dragTrackIndex = _project.Tracks.IndexOf(track);
            _dragStartMouseX = e.X;
            _dragOrigOffset = track.OffsetSeconds;
            _dragOrigTrimStart = track.TrimStartSeconds;
            _dragOrigTrimEnd = track.TrimEndSeconds > 0 ? track.TrimEndSeconds : track.SourceDuration;
            bool ctrlDown = (ModifierKeys & Keys.Control) == Keys.Control;

            if (e.X <= clip.Left + TrimHandleWidth)
            {
                if (ctrlDown)
                {
                    _dragMode = DragMode.FadeIn;
                    _dragOrigFade = track.FadeInSeconds;
                }
                else
                {
                    _dragMode = DragMode.TrimStart;
                }
            }
            else if (e.X >= clip.Right - TrimHandleWidth)
            {
                if (ctrlDown)
                {
                    _dragMode = DragMode.FadeOut;
                    _dragOrigFade = track.FadeOutSeconds;
                }
                else
                {
                    _dragMode = DragMode.TrimEnd;
                }
            }
            else
            {
                _dragMode = DragMode.MoveOffset;
            }
        }
        else
        {
            double sec = XToTime(e.X);
            PlayheadSeconds = sec;
            PlayheadSeeked?.Invoke(sec);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (_dragMode == DragMode.ScrubPlayhead)
        {
            double sec = XToTime(e.X);
            PlayheadSeconds = sec;
            PlayheadSeeked?.Invoke(sec);
            return;
        }

        if (_dragMode == DragMode.VideoTrimStart)
        {
            double deltaSec = (e.X - _dragStartMouseX) / _pixelsPerSecond;
            double maxTrim = Math.Max(0.0, _project.ReferenceVideoDuration - 0.1);
            _project.ReferenceVideoTrimStartSeconds = Math.Clamp(_dragOrigTrimStart + deltaSec, 0.0, maxTrim);
            UpdateScrollBars();
            Invalidate();
            return;
        }

        if (_dragMode == DragMode.TrackVolume && _dragTrackIndex >= 0 && _dragTrackIndex < _project.Tracks.Count)
        {
            AudioTrack track = _project.Tracks[_dragTrackIndex];
            Rectangle hdr = GetTrackHeaderRect(Math.Max(0, track.LaneIndex));
            var (_, _, _, volTrack) = GetHeaderButtons(hdr);
            UpdateTrackVolumeFromMouse(track, volTrack, e.X, notify: false);
            foreach (AudioTrack sibling in _project.GetTracksInLane(track.LaneIndex))
                sibling.Volume = track.Volume;
            return;
        }

        if (_dragMode != DragMode.None && _dragTrackIndex >= 0 && _dragTrackIndex < _project.Tracks.Count)
        {
            AudioTrack track = _project.Tracks[_dragTrackIndex];
            double deltaSec = (e.X - _dragStartMouseX) / _pixelsPerSecond;

            switch (_dragMode)
            {
                case DragMode.MoveOffset:
                {
                    track.OffsetSeconds = Math.Max(0.0, _dragOrigOffset + deltaSec);
                    int laneCount = Math.Max(1, _project.GetLaneCount());
                    int targetLane = Math.Clamp((e.Y - LanesTop + _scrollY) / LaneHeight, 0, laneCount - 1);
                    track.LaneIndex = targetLane;
                    break;
                }
                case DragMode.TrimStart:
                {
                    double maxDelta = Math.Max(0.0, (_dragOrigTrimEnd - 0.1) - _dragOrigTrimStart);
                    double clampedDelta = Math.Clamp(deltaSec, -_dragOrigTrimStart, maxDelta);
                    track.TrimStartSeconds = _dragOrigTrimStart + clampedDelta;
                    track.OffsetSeconds = Math.Max(0.0, _dragOrigOffset + clampedDelta);
                    break;
                }
                case DragMode.TrimEnd:
                {
                    double newEnd = Math.Clamp(_dragOrigTrimEnd + deltaSec, _dragOrigTrimStart + 0.1, track.SourceDuration);
                    track.TrimEndSeconds = newEnd;
                    break;
                }
                case DragMode.FadeIn:
                {
                    track.FadeInSeconds = Math.Clamp(_dragOrigFade + deltaSec, 0.0, track.ClipDuration);
                    break;
                }
                case DragMode.FadeOut:
                {
                    track.FadeOutSeconds = Math.Clamp(_dragOrigFade - deltaSec, 0.0, track.ClipDuration);
                    break;
                }
            }

            track.NormalizeRanges();
            UpdateScrollBars();
            Invalidate();
            return;
        }

        // Hover cursor update
        if (_project.HasReferenceVideo && e.Y >= RulerHeight && e.Y < LanesTop && e.X >= HeaderWidth)
        {
            int vx1 = TimeToX(0);
            Cursor = (e.X >= vx1 && e.X <= vx1 + TrimHandleWidth) ? Cursors.SizeWE : Cursors.Default;
            return;
        }

        if (e.Y >= LanesTop && e.X >= HeaderWidth)
        {
            int lane = (e.Y - LanesTop + _scrollY) / LaneHeight;
            if (lane >= 0 && lane < _project.GetLaneCount())
            {
                List<AudioTrack> laneItems = _project.GetTracksInLane(lane);
                AudioTrack? hit = FindTopClipAtPoint(laneItems, lane, e.Location);
                if (hit is not null)
                {
                    Rectangle clip = GetClipRect(hit, lane);
                    if (e.X <= clip.Left + TrimHandleWidth || e.X >= clip.Right - TrimHandleWidth)
                        Cursor = Cursors.SizeWE;
                    else
                        Cursor = Cursors.SizeAll;
                    return;
                }
            }
        }
        Cursor = Cursors.Default;
    }

    private AudioTrack? FindTopClipAtPoint(List<AudioTrack> laneTracks, int laneIndex, Point pt)
    {
        // Selected clip is drawn on top, so check it first
        AudioTrack? sel = laneTracks.FirstOrDefault(t => t.Id == _selectedTrackId);
        if (sel is not null && GetClipRect(sel, laneIndex).Contains(pt))
            return sel;

        for (int i = laneTracks.Count - 1; i >= 0; i--)
        {
            AudioTrack t = laneTracks[i];
            if (t.Id == _selectedTrackId) continue;
            if (GetClipRect(t, laneIndex).Contains(pt))
                return t;
        }
        return null;
    }

    private void UpdateTrackVolumeFromMouse(AudioTrack track, Rectangle volTrack, int mouseX, bool notify = true)
    {
        double frac = Math.Clamp((double)(mouseX - volTrack.Left) / Math.Max(1, volTrack.Width), 0.0, 1.0);
        track.Volume = Math.Round(frac * 2.0, 2);
        Invalidate();
        if (notify)
            TrackModified?.Invoke();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        DragMode finished = _dragMode;
        _dragMode = DragMode.None;
        _dragTrackIndex = -1;
        _dropTargetIndex = -1;
        Cursor = Cursors.Default;

        if (finished == DragMode.MoveOffset)
        {
            if (_selectedTrackId is Guid movedId)
            {
                AudioTrack? moved = _project.Tracks.FirstOrDefault(t => t.Id == movedId);
                if (moved is not null)
                {
                    // Inherit target lane's track-level volume, EQ, and mute/solo (fade in/out stays per-clip)
                    AudioTrack? laneRef = _project.GetTracksInLane(moved.LaneIndex)
                        .FirstOrDefault(t => t.Id != moved.Id && !t.IsSilence)
                        ?? _project.GetTracksInLane(moved.LaneIndex).FirstOrDefault(t => t.Id != moved.Id);
                    if (laneRef is not null)
                    {
                        moved.Volume = laneRef.Volume;
                        moved.EqBand1Db = laneRef.EqBand1Db;
                        moved.EqBand2Db = laneRef.EqBand2Db;
                        moved.EqBand3Db = laneRef.EqBand3Db;
                        moved.EqBand4Db = laneRef.EqBand4Db;
                        moved.EqBand5Db = laneRef.EqBand5Db;
                        moved.IsMuted = laneRef.IsMuted;
                        moved.IsSolo = laneRef.IsSolo;
                    }
                }
            }
            _project.CompactEmptyLanes();
            UpdateScrollBars();
            Invalidate();
            TrackModified?.Invoke();
            return;
        }

        if (finished == DragMode.VideoTrimStart)
            VideoTrimChanged?.Invoke();
        else if (finished is DragMode.TrimStart or DragMode.TrimEnd or DragMode.FadeIn or DragMode.FadeOut or DragMode.TrackVolume)
            TrackModified?.Invoke();
    }

    private void SelectTrack(Guid id)
    {
        if (_selectedTrackId != id)
        {
            _selectedTrackId = id;
            SelectedTrackChanged?.Invoke(id);
            Invalidate();
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (d <= 0)
        {
            var rectPath = new GraphicsPath();
            rectPath.AddRectangle(bounds);
            return rectPath;
        }
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
