using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal static class FilCard
    {
        public static void Paint(Graphics g, Control control, int radius)
        {
            g.Clear(control.Parent?.BackColor ?? Theme.Back);
            if (control.Width < 3 || control.Height < 3) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.5f, 0.5f, control.Width - 1.5f, control.Height - 1.5f);
            using (var path = Theme.RoundRect(rect, radius))
            {
                using (var b = new SolidBrush(Theme.Surface)) g.FillPath(b, path);
                using (var p = new Pen(Theme.Border, 1f)) g.DrawPath(p, path);
            }
            g.SmoothingMode = SmoothingMode.None;
        }

        public static int ButtonWidth(FlatButton button, string label, bool glyphOnTop)
        {
            int text = string.IsNullOrEmpty(label) ? 0 : TextRenderer.MeasureText(label, button.Font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            int arrow = button.ShowDropArrow ? Theme.S(14) : 0;
            if (glyphOnTop) return Math.Max(Theme.S(56), text + Theme.S(18)) + arrow;
            int glyph = string.IsNullOrEmpty(button.Glyph) || !Glyphs.Available ? 0 : Theme.S(26);
            return text + glyph + Theme.S(28) + arrow;
        }
    }

    internal sealed class FilIcons : IDisposable
    {
        public const int Folder = 0;
        public const int Desktop = 1;
        public const int Documents = 2;
        public const int Downloads = 3;
        public const int Drive = 4;
        public const int SystemDrive = 5;
        public const int File = 6;
        public const int Image = 7;
        public const int Video = 8;
        public const int Audio = 9;
        public const int Archive = 10;
        public const int Pdf = 11;
        public const int Word = 12;
        public const int Excel = 13;
        public const int Slides = 14;
        public const int Text = 15;
        public const int Code = 16;
        public const int Program = 17;
        private const int Count = 18;

        private static readonly Dictionary<string, int> Extensions = BuildExtensions();
        private readonly Bitmap[] _menuImages = new Bitmap[Count];
        private readonly Bitmap[] _listImages = new Bitmap[Count];
        private readonly int _menuSize;
        private bool _disposed;

        public FilIcons(int rowHeight)
        {
            int height = Math.Max(16, Math.Min(256, rowHeight));
            int iconSize = Math.Max(16, (int)Math.Round(height * 0.64));
            int width = Math.Min(256, iconSize + Theme.S(10));
            List = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(width, height) };
            for (int i = 0; i < Count; i++)
            {
                var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Color.Transparent);
                    Draw(g, i, new RectangleF((width - iconSize) / 2f, (height - iconSize) / 2f, iconSize, iconSize));
                }
                _listImages[i] = bmp;
                List.Images.Add(bmp);
            }
            _menuSize = Math.Max(16, Theme.S(20));
        }

        public ImageList List { get; }

        public Bitmap MenuImage(int index)
        {
            if (index < 0 || index >= Count) index = File;
            if (_disposed) return null;
            var bmp = _menuImages[index];
            if (bmp != null) return bmp;
            bmp = new Bitmap(_menuSize, _menuSize, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                Draw(g, index, new RectangleF(0, 0, _menuSize, _menuSize));
            }
            _menuImages[index] = bmp;
            return bmp;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            List.Dispose();
            for (int i = 0; i < _menuImages.Length; i++)
            {
                _menuImages[i]?.Dispose();
                _menuImages[i] = null;
            }
            for (int i = 0; i < _listImages.Length; i++)
            {
                _listImages[i]?.Dispose();
                _listImages[i] = null;
            }
        }

        public static int IndexFor(FsEntry entry)
        {
            if (entry == null) return File;
            switch (entry.Kind)
            {
                case FsEntry.KindDirectory:
                    return Folder;
                case FsEntry.KindDrive:
                    return entry.Name != null && entry.Name.EndsWith("(Windows)", StringComparison.OrdinalIgnoreCase) ? SystemDrive : Drive;
                case FsEntry.KindSpecial:
                    if (entry.Name == FilFs.NameDesktop) return Desktop;
                    if (entry.Name == FilFs.NameDocuments) return Documents;
                    if (entry.Name == FilFs.NameDownloads) return Downloads;
                    return Folder;
                default:
                    return ForFile(entry.Name);
            }
        }

        public static int ForFile(string name)
        {
            if (string.IsNullOrEmpty(name)) return File;
            int dot = name.LastIndexOf('.');
            if (dot <= 0 || dot >= name.Length - 1) return File;
            return Extensions.TryGetValue(name.Substring(dot + 1), out int kind) ? kind : File;
        }

        private static Dictionary<string, int> BuildExtensions()
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            void Add(int kind, string list)
            {
                foreach (var ext in list.Split(' ')) map[ext] = kind;
            }
            Add(Image, "jpg jpeg jfif png gif bmp webp tif tiff ico heic heif svg raw cr2 nef arw dng psd");
            Add(Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg 3gp ts vob");
            Add(Audio, "mp3 wav flac aac ogg m4a wma opus mid midi amr");
            Add(Archive, "zip rar 7z tar gz tgz bz2 xz cab iso lz zst");
            Add(Pdf, "pdf");
            Add(Word, "doc docx docm dot dotx rtf odt");
            Add(Excel, "xls xlsx xlsm xlsb csv ods");
            Add(Slides, "ppt pptx pptm pps ppsx odp");
            Add(Text, "txt log md ini cfg conf json xml yaml yml nfo");
            Add(Code, "cs cpp c h hpp js ts jsx tsx py java go rs php html htm css scss sql bat cmd ps1 sh vb lua rb kt swift");
            Add(Program, "exe msi com scr apk appx msix");
            return map;
        }

        public static void Draw(Graphics g, int index, RectangleF r)
        {
            var smoothing = g.SmoothingMode;
            var offset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            switch (index)
            {
                case Folder:
                    DrawFolder(g, r, Color.FromArgb(226, 166, 36), Color.FromArgb(255, 214, 104), Color.FromArgb(246, 186, 52), null);
                    break;
                case Desktop:
                    DrawFolder(g, r, Color.FromArgb(38, 110, 200), Color.FromArgb(92, 164, 245), Color.FromArgb(54, 130, 224), Glyphs.Monitor);
                    break;
                case Documents:
                    DrawFolder(g, r, Color.FromArgb(38, 110, 200), Color.FromArgb(92, 164, 245), Color.FromArgb(54, 130, 224), Glyphs.Document);
                    break;
                case Downloads:
                    DrawFolder(g, r, Color.FromArgb(21, 128, 61), Color.FromArgb(74, 196, 120), Color.FromArgb(34, 160, 86), Glyphs.Download);
                    break;
                case Drive:
                    DrawDrive(g, r, false);
                    break;
                case SystemDrive:
                    DrawDrive(g, r, true);
                    break;
                default:
                    DrawFile(g, r, index);
                    break;
            }
            g.SmoothingMode = smoothing;
            g.PixelOffsetMode = offset;
        }

        private static void DrawFolder(Graphics g, RectangleF r, Color back, Color front, Color frontDark, string glyph)
        {
            float x = r.X, y = r.Y, w = r.Width, h = r.Height;
            float radius = Math.Max(1f, w * 0.07f);
            using (var b = new SolidBrush(back))
            {
                using (var tab = Theme.RoundRect(new RectangleF(x + w * 0.06f, y + h * 0.13f, w * 0.42f, h * 0.2f), radius)) g.FillPath(b, tab);
                using (var body = Theme.RoundRect(new RectangleF(x + w * 0.06f, y + h * 0.21f, w * 0.88f, h * 0.65f), radius)) g.FillPath(b, body);
            }
            var face = new RectangleF(x + w * 0.06f, y + h * 0.33f, w * 0.88f, h * 0.53f);
            using (var path = Theme.RoundRect(face, radius))
            using (var lg = new LinearGradientBrush(new RectangleF(face.X, face.Y - 1, face.Width, face.Height + 2), front, frontDark, 90f))
                g.FillPath(lg, path);
            using (var pen = new Pen(Color.FromArgb(90, Color.White), Math.Max(1f, w * 0.03f)))
                g.DrawLine(pen, face.X + radius, face.Y + pen.Width, face.Right - radius, face.Y + pen.Width);
            if (glyph == null || !Glyphs.Available) return;
            using (var font = new Font(Glyphs.FontFamilyName, Math.Max(5f, h * 0.3f), FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(Color.White))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                var hint = g.TextRenderingHint;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.DrawString(glyph, font, brush, new RectangleF(face.X, face.Y + h * 0.02f, face.Width, face.Height), sf);
                g.TextRenderingHint = hint;
            }
        }

        private static void DrawDrive(Graphics g, RectangleF r, bool system)
        {
            float x = r.X, y = r.Y, w = r.Width, h = r.Height;
            var body = new RectangleF(x + w * 0.06f, y + h * 0.34f, w * 0.88f, h * 0.42f);
            using (var path = Theme.RoundRect(body, Math.Max(1f, w * 0.08f)))
            {
                using (var lg = new LinearGradientBrush(new RectangleF(body.X, body.Y - 1, body.Width, body.Height + 2), Color.FromArgb(246, 248, 250), Color.FromArgb(194, 201, 211), 90f)) g.FillPath(lg, path);
                using (var pen = new Pen(Color.FromArgb(124, 133, 146), Math.Max(1f, w * 0.035f))) g.DrawPath(pen, path);
            }
            float lineY = body.Y + body.Height * 0.66f;
            using (var pen = new Pen(Color.FromArgb(150, 158, 170), Math.Max(1f, w * 0.035f)))
                g.DrawLine(pen, body.X + w * 0.1f, lineY, body.X + body.Width * 0.58f, lineY);
            float led = Math.Max(2f, w * 0.1f);
            using (var b = new SolidBrush(Theme.Success)) g.FillEllipse(b, body.Right - w * 0.12f - led / 2f, lineY - led / 2f, led, led);
            if (!system) return;
            float s = w * 0.11f;
            float gap = Math.Max(0.8f, w * 0.025f);
            float ox = x + w * 0.12f;
            float oy = y + h * 0.06f;
            using (var b = new SolidBrush(Theme.Accent))
            {
                g.FillRectangle(b, ox, oy, s, s);
                g.FillRectangle(b, ox + s + gap, oy, s, s);
                g.FillRectangle(b, ox, oy + s + gap, s, s);
                g.FillRectangle(b, ox + s + gap, oy + s + gap, s, s);
            }
        }

        private static Color ColorFor(int kind)
        {
            switch (kind)
            {
                case Image: return Color.FromArgb(13, 148, 136);
                case Video: return Color.FromArgb(124, 58, 237);
                case Audio: return Color.FromArgb(219, 39, 119);
                case Archive: return Color.FromArgb(180, 120, 20);
                case Pdf: return Color.FromArgb(220, 38, 38);
                case Word: return Color.FromArgb(37, 99, 235);
                case Excel: return Color.FromArgb(22, 128, 61);
                case Slides: return Color.FromArgb(234, 88, 12);
                case Code: return Color.FromArgb(71, 85, 105);
                case Program: return Color.FromArgb(30, 41, 59);
                default: return Color.FromArgb(148, 163, 184);
            }
        }

        private static string LabelFor(int kind)
        {
            switch (kind)
            {
                case Pdf: return "PDF";
                case Word: return "W";
                case Excel: return "X";
                case Slides: return "P";
                case Code: return "</>";
                case Program: return "EXE";
                default: return null;
            }
        }

        private static void DrawFile(Graphics g, RectangleF r, int kind)
        {
            float w = r.Width, h = r.Height;
            float pw = w * 0.66f, ph = h * 0.86f;
            float px = r.X + (w - pw) / 2f, py = r.Y + (h - ph) / 2f;
            float fold = pw * 0.34f;
            float stroke = Math.Max(1f, w * 0.035f);
            var outline = Color.FromArgb(146, 155, 168);
            using (var page = new GraphicsPath())
            {
                page.AddLine(px, py, px + pw - fold, py);
                page.AddLine(px + pw - fold, py, px + pw, py + fold);
                page.AddLine(px + pw, py + fold, px + pw, py + ph);
                page.AddLine(px + pw, py + ph, px, py + ph);
                page.CloseFigure();
                using (var b = new SolidBrush(Color.White)) g.FillPath(b, page);
                using (var pen = new Pen(outline, stroke)) g.DrawPath(pen, page);
            }
            using (var corner = new GraphicsPath())
            {
                corner.AddLine(px + pw - fold, py, px + pw - fold, py + fold);
                corner.AddLine(px + pw - fold, py + fold, px + pw, py + fold);
                corner.CloseFigure();
                using (var b = new SolidBrush(Color.FromArgb(222, 227, 234))) g.FillPath(b, corner);
                using (var pen = new Pen(outline, stroke)) g.DrawPath(pen, corner);
            }
            var color = ColorFor(kind);
            var inner = new RectangleF(px + pw * 0.16f, py + ph * 0.42f, pw * 0.68f, ph * 0.44f);
            switch (kind)
            {
                case Image:
                    using (var b = new SolidBrush(color))
                    {
                        g.FillPolygon(b, new[]
                        {
                            new PointF(inner.X, inner.Bottom),
                            new PointF(inner.X + inner.Width * 0.36f, inner.Y + inner.Height * 0.32f),
                            new PointF(inner.X + inner.Width * 0.6f, inner.Y + inner.Height * 0.7f),
                            new PointF(inner.X + inner.Width * 0.76f, inner.Y + inner.Height * 0.5f),
                            new PointF(inner.Right, inner.Bottom)
                        });
                    }
                    float sun = inner.Width * 0.3f;
                    using (var b = new SolidBrush(Color.FromArgb(245, 158, 11))) g.FillEllipse(b, inner.Right - sun, inner.Y - sun * 0.55f, sun, sun);
                    break;
                case Video:
                    using (var path = Theme.RoundRect(inner, Math.Max(1f, inner.Height * 0.18f)))
                    using (var b = new SolidBrush(color))
                        g.FillPath(b, path);
                    float tri = inner.Height * 0.5f;
                    float cx = inner.X + inner.Width / 2f, cy = inner.Y + inner.Height / 2f;
                    using (var b = new SolidBrush(Color.White))
                        g.FillPolygon(b, new[] { new PointF(cx - tri * 0.4f, cy - tri / 2f), new PointF(cx - tri * 0.4f, cy + tri / 2f), new PointF(cx + tri * 0.5f, cy) });
                    break;
                case Audio:
                    float headW = inner.Width * 0.46f, headH = inner.Height * 0.36f;
                    var head = new RectangleF(inner.X + inner.Width * 0.04f, inner.Bottom - headH, headW, headH);
                    using (var b = new SolidBrush(color)) g.FillEllipse(b, head);
                    using (var pen = new Pen(color, Math.Max(1f, w * 0.06f)))
                    {
                        float stem = head.Right - pen.Width / 2f;
                        g.DrawLine(pen, stem, head.Y + headH / 2f, stem, inner.Y - inner.Height * 0.1f);
                        g.DrawLine(pen, stem, inner.Y - inner.Height * 0.1f, inner.Right, inner.Y + inner.Height * 0.18f);
                    }
                    break;
                case Archive:
                    float seg = Math.Max(1f, ph * 0.085f);
                    float zx = px + pw * 0.36f;
                    using (var b = new SolidBrush(color))
                    {
                        for (int i = 0; i < 6; i++) g.FillRectangle(b, i % 2 == 0 ? zx : zx + seg, py + ph * 0.06f + i * seg, seg, seg * 0.85f);
                        using (var path = Theme.RoundRect(new RectangleF(zx - seg * 0.2f, py + ph * 0.62f, seg * 2.4f, seg * 2.2f), Math.Max(0.5f, seg * 0.4f))) g.FillPath(b, path);
                    }
                    break;
                case Text:
                case File:
                    using (var pen = new Pen(kind == Text ? Color.FromArgb(120, 132, 148) : Color.FromArgb(200, 206, 214), Math.Max(1f, h * 0.045f)))
                    {
                        int lines = kind == Text ? 4 : 3;
                        for (int i = 0; i < lines; i++)
                        {
                            float ly = py + ph * (0.36f + i * 0.15f);
                            g.DrawLine(pen, px + pw * 0.18f, ly, px + pw * (i == lines - 1 ? 0.56f : 0.82f), ly);
                        }
                    }
                    break;
                default:
                    var band = new RectangleF(px - pw * 0.12f, py + ph * 0.46f, pw * 0.92f, ph * 0.32f);
                    using (var path = Theme.RoundRect(band, Math.Max(1f, band.Height * 0.18f)))
                    using (var b = new SolidBrush(color))
                        g.FillPath(b, path);
                    DrawLabel(g, LabelFor(kind), band);
                    break;
            }
        }

        private static void DrawLabel(Graphics g, string label, RectangleF band)
        {
            if (string.IsNullOrEmpty(label)) return;
            var hint = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            float size = band.Height * 0.72f;
            using (var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var brush = new SolidBrush(Color.White))
            {
                while (true)
                {
                    using (var font = new Font(Theme.FontFamilyName, Math.Max(4f, size), FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        var measured = g.MeasureString(label, font, PointF.Empty, sf);
                        if (measured.Width <= band.Width * 0.94f || size <= 4f)
                        {
                            if (measured.Width > band.Width && label.Length > 1)
                            {
                                label = label.Substring(0, 1);
                                continue;
                            }
                            g.DrawString(label, font, brush, band, sf);
                            break;
                        }
                    }
                    size -= 0.5f;
                }
            }
            g.TextRenderingHint = hint;
        }
    }

    internal sealed class FilListView : ListView
    {
        private const int WmLButtonDown = 0x0201;
        private const int WmLButtonDblClk = 0x0203;
        private int _dropIndex = -1;
        private int _sortColumn = -1;
        private bool _sortAscending = true;

        public FilListView()
        {
            View = View.Details;
            FullRowSelect = true;
            HideSelection = false;
            MultiSelect = true;
            VirtualMode = true;
            DoubleBuffered = true;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.Clickable;
            UseCompatibleStateImageBehavior = false;
            AllowColumnReorder = false;
            LabelEdit = false;
            AllowDrop = true;
            Font = Theme.Normal;
            ForeColor = Theme.Text;
            BackColor = Theme.Surface;
        }

        public bool ToggleMode { get; set; }

        public event Action<int> ToggleDoubleTap;

        public int TopIndex
        {
            get
            {
                if (!IsHandleCreated || VirtualListSize == 0) return 0;
                return FilNative.SendMessage(Handle, FilNative.LvmGetTopIndex, IntPtr.Zero, IntPtr.Zero).ToInt32();
            }
        }

        public int HeaderHeight
        {
            get
            {
                if (!IsHandleCreated) return 0;
                IntPtr header = FilNative.SendMessage(Handle, FilNative.LvmGetHeader, IntPtr.Zero, IntPtr.Zero);
                if (header == IntPtr.Zero || !FilNative.GetWindowRect(header, out var rect)) return 0;
                return Math.Max(0, rect.Bottom - rect.Top);
            }
        }

        public int SelectedCount => IsHandleCreated && VirtualListSize > 0 ? SelectedIndices.Count : 0;

        public void SetItemState(int index, int mask, int state)
        {
            if (!IsHandleCreated) return;
            var item = new FilNative.ListViewItemState { StateMask = mask, State = state };
            FilNative.SendMessage(Handle, FilNative.LvmSetItemState, new IntPtr(index), ref item);
        }

        public void SelectAllItems()
        {
            if (VirtualListSize > 0) SetItemState(-1, FilNative.LvisSelected, FilNative.LvisSelected);
        }

        public void ClearSelection()
        {
            if (VirtualListSize > 0) SetItemState(-1, FilNative.LvisSelected, 0);
        }

        public void SelectIndex(int index, bool focus)
        {
            if (index < 0 || index >= VirtualListSize) return;
            int mask = FilNative.LvisSelected | (focus ? FilNative.LvisFocused : 0);
            SetItemState(index, mask, mask);
        }

        public void ScrollToTop(int index)
        {
            if (!IsHandleCreated || VirtualListSize == 0) return;
            index = Math.Max(0, Math.Min(index, VirtualListSize - 1));
            int top = TopIndex;
            if (index == top) return;
            int height;
            try { height = GetItemRect(Math.Min(top, VirtualListSize - 1)).Height; }
            catch (Exception) { return; }
            if (height <= 0) return;
            FilNative.SendMessage(Handle, FilNative.LvmScroll, IntPtr.Zero, new IntPtr((index - top) * height));
        }

        public void SetDropHighlight(int index)
        {
            if (index == _dropIndex) return;
            if (_dropIndex >= 0 && _dropIndex < VirtualListSize) SetItemState(_dropIndex, FilNative.LvisDropHilited, 0);
            _dropIndex = index >= 0 && index < VirtualListSize ? index : -1;
            if (_dropIndex >= 0) SetItemState(_dropIndex, FilNative.LvisDropHilited, FilNative.LvisDropHilited);
        }

        public void SetSortIndicator(int column, bool ascending)
        {
            _sortColumn = column;
            _sortAscending = ascending;
            ApplySortIndicator();
        }

        public int IndexAt(Point clientPoint)
        {
            if (!IsHandleCreated || VirtualListSize == 0) return -1;
            try
            {
                var info = HitTest(clientPoint);
                return info.Item != null ? info.Item.Index : -1;
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private void ApplySortIndicator()
        {
            if (!IsHandleCreated) return;
            IntPtr header = FilNative.SendMessage(Handle, FilNative.LvmGetHeader, IntPtr.Zero, IntPtr.Zero);
            if (header == IntPtr.Zero) return;
            for (int i = 0; i < Columns.Count; i++)
            {
                var item = new FilNative.HeaderItem { Mask = FilNative.HdiFormat };
                if (FilNative.SendMessage(header, FilNative.HdmGetItem, new IntPtr(i), ref item) == IntPtr.Zero) continue;
                item.Format &= ~(FilNative.HdfSortUp | FilNative.HdfSortDown);
                if (i == _sortColumn) item.Format |= _sortAscending ? FilNative.HdfSortUp : FilNative.HdfSortDown;
                FilNative.SendMessage(header, FilNative.HdmSetItem, new IntPtr(i), ref item);
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { FilNative.SetWindowTheme(Handle, "Explorer", null); }
            catch (Exception) { }
            if (_sortColumn >= 0) ApplySortIndicator();
        }

        protected override void WndProc(ref Message m)
        {
            if (ToggleMode && (m.Msg == WmLButtonDown || m.Msg == WmLButtonDblClk))
            {
                long lp = m.LParam.ToInt64();
                var point = new Point(unchecked((short)(lp & 0xFFFF)), unchecked((short)((lp >> 16) & 0xFFFF)));
                if (!Focused) Focus();
                int index = IndexAt(point);
                if (index >= 0)
                {
                    bool selected = SelectedIndices.Contains(index);
                    SetItemState(index, FilNative.LvisSelected | FilNative.LvisFocused, (selected ? 0 : FilNative.LvisSelected) | FilNative.LvisFocused);
                    if (m.Msg == WmLButtonDblClk) ToggleDoubleTap?.Invoke(index);
                }
                return;
            }
            base.WndProc(ref m);
        }
    }

    internal sealed class FilPathBox : Control
    {
        private readonly TextBox _box;
        private readonly FlatButton _go;
        private string _cue = "";
        private string _shown = "";

        public FilPathBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            _box = new TextBox { BorderStyle = BorderStyle.None, Font = Theme.Medium, BackColor = Theme.Surface, ForeColor = Theme.Text };
            _go = new FlatButton { Kind = FlatKind.Ghost, Glyph = Glyphs.Forward, GlyphSize = 12f, Text = Glyphs.Available ? "" : "Đi" };
            _box.KeyDown += OnBoxKeyDown;
            _box.GotFocus += (s, e) =>
            {
                Invalidate();
                if (_box.IsHandleCreated) _box.BeginInvoke(new Action(_box.SelectAll));
            };
            _box.LostFocus += (s, e) =>
            {
                Invalidate();
                if (_box.Text != _shown && !_go.Focused) _box.Text = _shown;
            };
            _box.HandleCreated += (s, e) => ApplyCue();
            _go.Click += (s, e) => Submit();
            Controls.Add(_box);
            Controls.Add(_go);
        }

        public event Action<string> Submitted;

        public FlatButton GoButton => _go;

        public string Cue
        {
            get => _cue;
            set
            {
                _cue = value ?? "";
                ApplyCue();
            }
        }

        public void ShowPath(string text)
        {
            _shown = text ?? "";
            if (!_box.Focused) _box.Text = _shown;
        }

        public void SetInputEnabled(bool enabled)
        {
            _box.ReadOnly = !enabled;
            _go.Enabled = enabled;
        }

        private void Submit()
        {
            string text = (_box.Text ?? "").Trim();
            Submitted?.Invoke(text);
        }

        private void OnBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (!_box.ReadOnly) Submit();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                _box.Text = _shown;
                _box.SelectAll();
            }
        }

        private void ApplyCue()
        {
            if (!_box.IsHandleCreated) return;
            FilNative.SendMessage(_box.Handle, FilNative.EmSetCueBanner, new IntPtr(1), _cue);
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int h = Height;
            int inset = Theme.S(3);
            int goSize = Math.Max(1, h - inset * 2);
            _go.SetBounds(Width - goSize - inset, inset, goSize, goSize);
            int boxHeight = _box.PreferredHeight;
            int left = Theme.S(12);
            _box.SetBounds(left, Math.Max(0, (h - boxHeight) / 2), Math.Max(10, _go.Left - left - Theme.S(4)), boxHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Surface);
            if (Width < 3 || Height < 3) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool focused = _box.Focused;
            float stroke = focused ? Math.Max(1.5f, Theme.S(1.6f)) : 1f;
            var rect = new RectangleF(stroke / 2f, stroke / 2f, Width - stroke - 1f, Height - stroke - 1f);
            using (var path = Theme.RoundRect(rect, Theme.S(8f)))
            {
                using (var b = new SolidBrush(Theme.Surface)) g.FillPath(b, path);
                using (var p = new Pen(focused ? Theme.Accent : Theme.Border, stroke)) g.DrawPath(p, path);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _box.Focus();
        }
    }

    internal sealed class FilSplitter : Control
    {
        private bool _hover;
        private bool _dragging;
        private int _startY;

        public FilSplitter()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Cursor = Cursors.HSplit;
        }

        public event Action DragStarted;

        public event Action<int> Dragging;

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.Back);
            int w = Theme.S(56);
            int h = Math.Max(2, Theme.S(4));
            if (Width < w || Height < h) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF((Width - w) / 2f, (Height - h) / 2f, w, h);
            using (var path = Theme.RoundRect(r, h / 2f))
            using (var b = new SolidBrush(_hover || _dragging ? Theme.TextMuted : Color.FromArgb(196, 202, 210)))
                g.FillPath(b, path);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragging = true;
                _startY = MousePosition.Y;
                Capture = true;
                DragStarted?.Invoke();
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging) Dragging?.Invoke(MousePosition.Y - _startY);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_dragging)
            {
                _dragging = false;
                Capture = false;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (_dragging && !Capture)
            {
                _dragging = false;
                Invalidate();
            }
            base.OnMouseCaptureChanged(e);
        }
    }

    internal static class FilDialog
    {
        public static bool Confirm(IWin32Window owner, string title, string message, string okText, bool danger)
        {
            return Show(owner, title, message, danger ? Glyphs.Delete : Glyphs.Info, danger ? Theme.Danger : Theme.Accent, okText, danger ? FlatKind.Danger : FlatKind.Primary, "Hủy") == DialogResult.OK;
        }

        public static void Info(IWin32Window owner, string title, string message, bool error)
        {
            Show(owner, title, message, Glyphs.Info, error ? Theme.Danger : Theme.Accent, "Đóng", FlatKind.Primary, null);
        }

        private static DialogResult Show(IWin32Window owner, string title, string message, string glyph, Color glyphColor, string okText, FlatKind okKind, string cancelText)
        {
            using (var f = new Form())
            {
                Theme.ApplyForm(f);
                f.Text = title ?? "";
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.KeyPreview = true;
                f.StartPosition = owner == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
                int width = Theme.S(500);
                int textLeft = Theme.S(76);
                int textWidth = width - textLeft - Theme.S(22);
                string text = (message ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
                var measured = TextRenderer.MeasureText(text, Theme.Normal, new Size(textWidth - Theme.S(6), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
                int maxText = Theme.S(320);
                int textHeight = Math.Max(Theme.S(44), Math.Min(maxText, measured.Height + Theme.S(10)));
                var icon = new Label
                {
                    Text = Glyphs.Available ? glyph : "!",
                    Font = Glyphs.Available ? Theme.GlyphFont(20f) : Theme.Title,
                    ForeColor = glyphColor,
                    BackColor = Theme.Back,
                    AutoSize = false,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Bounds = new Rectangle(Theme.S(20), Theme.S(20), Theme.S(40), Theme.S(40))
                };
                var body = new TextBox
                {
                    Text = text,
                    ReadOnly = true,
                    Multiline = true,
                    WordWrap = true,
                    BorderStyle = BorderStyle.None,
                    BackColor = Theme.Back,
                    ForeColor = Theme.Text,
                    Font = Theme.Normal,
                    TabStop = false,
                    ScrollBars = measured.Height + Theme.S(10) > maxText ? ScrollBars.Vertical : ScrollBars.None,
                    Bounds = new Rectangle(textLeft, Theme.S(26), textWidth, textHeight)
                };
                int buttonsTop = Math.Max(body.Bottom, icon.Bottom) + Theme.S(20);
                var ok = new FlatButton { Text = okText ?? "Đồng ý", Kind = okKind, Font = Theme.Medium, Size = new Size(Theme.S(140), Theme.S(44)) };
                ok.Location = new Point(width - Theme.S(20) - ok.Width, buttonsTop);
                ok.Click += (s, e) =>
                {
                    f.DialogResult = DialogResult.OK;
                    f.Close();
                };
                f.Controls.Add(icon);
                f.Controls.Add(body);
                f.Controls.Add(ok);
                FlatButton cancel = null;
                if (cancelText != null)
                {
                    cancel = new FlatButton { Text = cancelText, Kind = FlatKind.Secondary, Font = Theme.Medium, Size = new Size(Theme.S(120), Theme.S(44)) };
                    cancel.Location = new Point(ok.Left - Theme.S(10) - cancel.Width, buttonsTop);
                    cancel.Click += (s, e) =>
                    {
                        f.DialogResult = DialogResult.Cancel;
                        f.Close();
                    };
                    f.Controls.Add(cancel);
                }
                f.ClientSize = new Size(width, buttonsTop + ok.Height + Theme.S(18));
                f.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Escape)
                    {
                        e.Handled = true;
                        f.DialogResult = cancel != null ? DialogResult.Cancel : DialogResult.OK;
                        f.Close();
                    }
                    else if (e.KeyCode == Keys.Enter)
                    {
                        e.Handled = true;
                        f.DialogResult = DialogResult.OK;
                        f.Close();
                    }
                };
                f.Shown += (s, e) =>
                {
                    body.SelectionStart = 0;
                    body.SelectionLength = 0;
                    f.ActiveControl = null;
                };
                return f.ShowDialog(owner);
            }
        }
    }

    internal sealed class FilTransferList : Control
    {
        private static readonly TransferItem[] Empty = new TransferItem[0];
        private readonly VScrollBar _bar;
        private TransferItem[] _items = Empty;
        private int _offset;
        private int _selectedId = -1;
        private int _hoverIndex = -1;
        private bool _hoverButton;
        private bool _pressed;
        private bool _dragScroll;
        private Point _downPoint;
        private int _downOffset;
        private bool _updatingBar;
        private bool _barShown;
        private string _emptyText = "";

        public FilTransferList()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.Surface;
            RowHeight = Theme.S(62);
            _bar = new VScrollBar { Visible = false, TabStop = false };
            _bar.ValueChanged += (s, e) =>
            {
                if (_updatingBar) return;
                _offset = _bar.Value;
                LastUserScrollMs = Clock.NowMs;
                Invalidate();
            };
            Controls.Add(_bar);
        }

        public int RowHeight { get; }

        public long LastUserScrollMs { get; private set; }

        public Func<TransferItem, string> ButtonGlyph;

        public event Action<TransferItem> ButtonClicked;

        public event Action<TransferItem> ItemActivated;

        public event Action<TransferItem, Point> MenuRequested;

        public event Action SelectionChanged;

        public string EmptyText
        {
            get => _emptyText;
            set
            {
                _emptyText = value ?? "";
                if (_items.Length == 0) Invalidate();
            }
        }

        public TransferItem SelectedItem
        {
            get
            {
                int index = IndexOf(_selectedId);
                return index >= 0 ? _items[index] : null;
            }
        }

        public void SetItems(TransferItem[] items)
        {
            _items = items ?? Empty;
            if (_selectedId >= 0 && IndexOf(_selectedId) < 0)
            {
                _selectedId = -1;
                SelectionChanged?.Invoke();
            }
            if (_hoverIndex >= _items.Length) _hoverIndex = -1;
            UpdateBar();
            Invalidate();
        }

        public void EnsureVisible(int id)
        {
            int index = IndexOf(id);
            if (index < 0) return;
            int top = index * RowHeight;
            int bottom = top + RowHeight;
            int target = _offset;
            if (top < _offset) target = top;
            else if (bottom > _offset + Height) target = bottom - Height;
            if (target != _offset) ScrollTo(target, false);
        }

        private int IndexOf(int id)
        {
            if (id < 0) return -1;
            var items = _items;
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i].Id == id) return i;
            }
            return -1;
        }

        private int ContentWidth => Math.Max(1, Width - (_barShown ? _bar.Width : 0));

        private int MaxOffset => Math.Max(0, _items.Length * RowHeight - Height);

        private void ScrollTo(int offset, bool byUser)
        {
            offset = Math.Max(0, Math.Min(offset, MaxOffset));
            if (offset == _offset) return;
            _offset = offset;
            if (byUser) LastUserScrollMs = Clock.NowMs;
            if (_barShown)
            {
                _updatingBar = true;
                try { _bar.Value = Math.Max(_bar.Minimum, Math.Min(_bar.Maximum, _offset)); }
                finally { _updatingBar = false; }
            }
            Invalidate();
        }

        private void UpdateBar()
        {
            int content = _items.Length * RowHeight;
            int view = Math.Max(1, Height);
            _updatingBar = true;
            try
            {
                if (content > view)
                {
                    _offset = Math.Max(0, Math.Min(_offset, content - view));
                    _bar.Minimum = 0;
                    _bar.Maximum = content - 1;
                    _bar.LargeChange = view;
                    _bar.SmallChange = Math.Max(1, RowHeight / 2);
                    _bar.Value = _offset;
                    if (!_barShown)
                    {
                        _barShown = true;
                        LayoutBar();
                        _bar.Visible = true;
                    }
                }
                else
                {
                    _offset = 0;
                    if (_barShown)
                    {
                        _barShown = false;
                        _bar.Visible = false;
                    }
                }
            }
            finally
            {
                _updatingBar = false;
            }
        }

        private void LayoutBar()
        {
            int w = SystemInformation.VerticalScrollBarWidth;
            _bar.SetBounds(Width - w, 0, w, Height);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutBar();
            UpdateBar();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            int width = ContentWidth;
            var items = _items;
            if (items.Length == 0)
            {
                if (_emptyText.Length > 0)
                {
                    TextRenderer.DrawText(g, _emptyText, Theme.Normal, new Rectangle(Theme.S(24), 0, Math.Max(1, width - Theme.S(48)), Height), Theme.TextMuted,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                }
                return;
            }
            int first = Math.Max(0, _offset / RowHeight);
            int last = Math.Min(items.Length - 1, (_offset + Height) / RowHeight);
            for (int i = first; i <= last; i++)
            {
                var rect = new Rectangle(0, i * RowHeight - _offset, width, RowHeight);
                if (rect.IntersectsWith(e.ClipRectangle)) DrawRow(g, items[i], i, rect);
            }
        }

        private Rectangle ButtonRect(Rectangle row)
        {
            int size = Theme.S(40);
            return new Rectangle(row.Right - Theme.S(12) - size, row.Top + (row.Height - size) / 2, size, size);
        }

        private void DrawRow(Graphics g, TransferItem item, int index, Rectangle r)
        {
            bool selected = item.Id == _selectedId;
            bool hover = index == _hoverIndex;
            var back = selected ? Theme.AccentLight : hover ? Color.FromArgb(246, 248, 251) : Theme.Surface;
            using (var b = new SolidBrush(back)) g.FillRectangle(b, r);
            using (var p = new Pen(Color.FromArgb(234, 237, 241))) g.DrawLine(p, r.Left + Theme.S(12), r.Bottom - 1, r.Right - Theme.S(12), r.Bottom - 1);
            int pad = Theme.S(12);
            int circleSize = Theme.S(36);
            var circle = new Rectangle(r.Left + pad, r.Top + (r.Height - circleSize) / 2, circleSize, circleSize);
            DrawDirection(g, circle, item.Upload, item.Status);
            string glyph = ButtonGlyph?.Invoke(item);
            var button = ButtonRect(r);
            int left = circle.Right + Theme.S(12);
            int right = glyph != null ? button.Left - Theme.S(10) : r.Right - pad;
            int textWidth = Math.Max(10, right - left);
            string status = StatusText(item);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter;
            int statusWidth = TextRenderer.MeasureText(g, status, Theme.Small, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
            int lineTop = r.Top + Theme.S(8);
            int lineHeight = Theme.S(20);
            TextRenderer.DrawText(g, item.Name, Theme.Font(10f, FontStyle.Bold), new Rectangle(left, lineTop, Math.Max(1, textWidth - statusWidth - Theme.S(10)), lineHeight), Theme.Text, flags | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, status, Theme.Small, new Rectangle(right - statusWidth, lineTop, statusWidth, lineHeight), StatusColor(item.Status), flags | TextFormatFlags.Right);
            var track = new Rectangle(left, r.Top + Theme.S(32), textWidth, Math.Max(3, Theme.S(6)));
            DrawProgress(g, track, item);
            var detailColor = item.Status == TransferStatus.Failed ? Theme.Danger : Theme.TextMuted;
            TextRenderer.DrawText(g, DetailText(item), Theme.Small, new Rectangle(left, r.Top + Theme.S(40), textWidth, Theme.S(18)), detailColor, flags | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
            if (glyph != null) DrawButton(g, button, glyph, hover && _hoverButton);
        }

        private static void DrawDirection(Graphics g, Rectangle circle, bool upload, TransferStatus status)
        {
            var tone = upload ? Theme.Accent : Theme.Success;
            var light = upload ? Theme.AccentLight : Color.FromArgb(220, 246, 231);
            if (status == TransferStatus.Failed)
            {
                tone = Theme.Danger;
                light = Color.FromArgb(254, 226, 226);
            }
            else if (status == TransferStatus.Cancelled || status == TransferStatus.Skipped)
            {
                tone = Theme.TextMuted;
                light = Color.FromArgb(238, 240, 243);
            }
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(light)) g.FillEllipse(b, circle);
            float cx = circle.Left + circle.Width / 2f;
            float top = circle.Top + circle.Height * 0.27f;
            float bottom = circle.Top + circle.Height * 0.73f;
            float wing = circle.Width * 0.19f;
            using (var pen = new Pen(tone, Math.Max(1.5f, Theme.S(2.2f))) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLine(pen, cx, top, cx, bottom);
                if (upload) g.DrawLines(pen, new[] { new PointF(cx - wing, top + wing), new PointF(cx, top), new PointF(cx + wing, top + wing) });
                else g.DrawLines(pen, new[] { new PointF(cx - wing, bottom - wing), new PointF(cx, bottom), new PointF(cx + wing, bottom - wing) });
            }
            g.SmoothingMode = old;
        }

        private static void DrawProgress(Graphics g, Rectangle track, TransferItem item)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float radius = track.Height / 2f;
            using (var path = Theme.RoundRect(track, radius))
            using (var b = new SolidBrush(Color.FromArgb(232, 236, 241)))
                g.FillPath(b, path);
            double fraction = Fraction(item);
            if (fraction > 0)
            {
                int w = (int)Math.Round(track.Width * fraction);
                w = Math.Max(track.Height, Math.Min(track.Width, w));
                using (var path = Theme.RoundRect(new Rectangle(track.X, track.Y, w, track.Height), radius))
                using (var b = new SolidBrush(ProgressColor(item.Status)))
                    g.FillPath(b, path);
            }
            g.SmoothingMode = old;
        }

        private static void DrawButton(Graphics g, Rectangle r, string glyph, bool hot)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(hot ? Color.FromArgb(218, 227, 238) : Color.FromArgb(240, 243, 247))) g.FillEllipse(b, r);
            g.SmoothingMode = old;
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            if (Glyphs.Available) TextRenderer.DrawText(g, glyph, Theme.GlyphFont(11f), r, Theme.Text, flags);
            else TextRenderer.DrawText(g, FallbackText(glyph), Theme.Medium, r, Theme.Text, flags);
        }

        private static string FallbackText(string glyph)
        {
            if (glyph == Glyphs.Close) return "×";
            if (glyph == Glyphs.Refresh) return "↻";
            if (glyph == Glyphs.Info) return "i";
            return "…";
        }

        public static double Fraction(TransferItem item)
        {
            if (item.Status == TransferStatus.Completed) return 1;
            if (item.Size <= 0) return 0;
            double f = (double)item.Done / item.Size;
            return f < 0 ? 0 : f > 1 ? 1 : f;
        }

        public static string Percent(TransferItem item) => ((int)Math.Floor(Fraction(item) * 100)).ToString();

        public static string StatusText(TransferItem item)
        {
            switch (item.Status)
            {
                case TransferStatus.Queued: return "Đang chờ";
                case TransferStatus.Running: return item.Size > 0 ? "Đang truyền " + Percent(item) + "%" : "Đang truyền";
                case TransferStatus.Completed: return "Hoàn tất";
                case TransferStatus.Failed: return "Lỗi";
                case TransferStatus.Cancelled: return "Đã hủy";
                case TransferStatus.Skipped: return "Đã bỏ qua";
                default: return "";
            }
        }

        private static Color StatusColor(TransferStatus status)
        {
            switch (status)
            {
                case TransferStatus.Running: return Theme.Accent;
                case TransferStatus.Completed: return Theme.Success;
                case TransferStatus.Failed: return Theme.Danger;
                default: return Theme.TextMuted;
            }
        }

        private static Color ProgressColor(TransferStatus status)
        {
            switch (status)
            {
                case TransferStatus.Completed: return Theme.Success;
                case TransferStatus.Failed: return Color.FromArgb(239, 120, 120);
                case TransferStatus.Cancelled:
                case TransferStatus.Skipped: return Color.FromArgb(176, 184, 194);
                default: return Theme.Accent;
            }
        }

        public static string PlaceText(TransferItem item)
        {
            string path = item.Upload ? item.RemotePath : item.LocalPath;
            string folder = FilPath.Parent(path);
            if (string.IsNullOrEmpty(folder)) folder = path;
            return (item.Upload ? "Máy kia: " : "Máy này: ") + folder;
        }

        public static string DetailText(TransferItem item)
        {
            string where = PlaceText(item);
            switch (item.Status)
            {
                case TransferStatus.Queued:
                    return (item.Size > 0 ? Fmt.Bytes(item.Size) + " · " : "") + "Chờ đến lượt · " + where;
                case TransferStatus.Running:
                    var sb = new StringBuilder();
                    sb.Append(Fmt.Bytes(item.Done));
                    if (item.Size > 0) sb.Append(" / ").Append(Fmt.Bytes(item.Size));
                    double speed = item.SpeedBps;
                    if (speed > 1)
                    {
                        sb.Append(" · ").Append(Fmt.Speed(speed));
                        if (item.Size > item.Done)
                        {
                            double seconds = (item.Size - item.Done) / speed;
                            if (seconds < 360000) sb.Append(" · còn ").Append(Fmt.Duration(TimeSpan.FromSeconds(Math.Ceiling(seconds))));
                        }
                    }
                    sb.Append(" · ").Append(where);
                    return sb.ToString();
                case TransferStatus.Completed:
                    return Fmt.Bytes(item.Size) + (item.SpeedBps > 1 ? " · " + Fmt.Speed(item.SpeedBps) : "") + " · " + where;
                case TransferStatus.Failed:
                    return string.IsNullOrEmpty(item.Error) ? "Truyền tệp thất bại" : item.Error;
                case TransferStatus.Cancelled:
                    return (item.Done > 0 && item.Size > 0 ? "Dừng ở " + Percent(item) + "% · " : "") + where;
                case TransferStatus.Skipped:
                    return (string.IsNullOrEmpty(item.Error) ? "Đã có tệp trùng tên" : item.Error) + " · " + where;
                default:
                    return where;
            }
        }

        private int HitIndex(Point p)
        {
            if (p.X < 0 || p.X >= ContentWidth || p.Y < 0 || p.Y >= Height) return -1;
            int index = (p.Y + _offset) / RowHeight;
            return index >= 0 && index < _items.Length ? index : -1;
        }

        private bool HitButton(int index, Point p)
        {
            if (index < 0 || ButtonGlyph == null || ButtonGlyph(_items[index]) == null) return false;
            var row = new Rectangle(0, index * RowHeight - _offset, ContentWidth, RowHeight);
            var button = ButtonRect(row);
            button.Inflate(Theme.S(4), Theme.S(4));
            return button.Contains(p);
        }

        private void SelectIndex(int index)
        {
            int id = index >= 0 && index < _items.Length ? _items[index].Id : -1;
            if (id == _selectedId) return;
            _selectedId = id;
            Invalidate();
            SelectionChanged?.Invoke();
        }

        private void EnsureIndexVisible(int index)
        {
            if (index >= 0 && index < _items.Length) EnsureVisible(_items[index].Id);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (!Focused) Focus();
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                _dragScroll = false;
                _downPoint = e.Location;
                _downOffset = _offset;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_pressed && (e.Button & MouseButtons.Left) != 0)
            {
                int dy = e.Y - _downPoint.Y;
                if (!_dragScroll && Math.Abs(dy) > Theme.S(8)) _dragScroll = true;
                if (_dragScroll)
                {
                    ScrollTo(_downOffset - dy, true);
                    return;
                }
            }
            int index = HitIndex(e.Location);
            bool overButton = HitButton(index, e.Location);
            if (index != _hoverIndex || overButton != _hoverButton)
            {
                _hoverIndex = index;
                _hoverButton = overButton;
                Cursor = overButton ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _pressed)
            {
                _pressed = false;
                if (!_dragScroll)
                {
                    int index = HitIndex(e.Location);
                    if (index >= 0)
                    {
                        var item = _items[index];
                        if (HitButton(index, e.Location))
                        {
                            SelectIndex(index);
                            ButtonClicked?.Invoke(item);
                        }
                        else
                        {
                            SelectIndex(index);
                        }
                    }
                    else
                    {
                        SelectIndex(-1);
                    }
                }
                _dragScroll = false;
            }
            else if (e.Button == MouseButtons.Right)
            {
                int index = HitIndex(e.Location);
                if (index >= 0) SelectIndex(index);
                MenuRequested?.Invoke(index >= 0 ? _items[index] : null, e.Location);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int index = HitIndex(e.Location);
                if (index >= 0 && !HitButton(index, e.Location)) ItemActivated?.Invoke(_items[index]);
            }
            base.OnMouseDoubleClick(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_hoverIndex != -1 || _hoverButton)
            {
                _hoverIndex = -1;
                _hoverButton = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture)
            {
                _pressed = false;
                _dragScroll = false;
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollTo(_offset - e.Delta * RowHeight / 120, true);
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Up:
                case Keys.Down:
                case Keys.Home:
                case Keys.End:
                case Keys.PageUp:
                case Keys.PageDown:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int count = _items.Length;
            int index = IndexOf(_selectedId);
            int page = Math.Max(1, Height / RowHeight - 1);
            int target;
            switch (e.KeyCode)
            {
                case Keys.Up: target = index <= 0 ? 0 : index - 1; break;
                case Keys.Down: target = index < 0 ? 0 : index + 1; break;
                case Keys.PageUp: target = index < 0 ? 0 : index - page; break;
                case Keys.PageDown: target = index < 0 ? 0 : index + page; break;
                case Keys.Home: target = 0; break;
                case Keys.End: target = count - 1; break;
                case Keys.Enter:
                    if (index >= 0) ItemActivated?.Invoke(_items[index]);
                    e.Handled = true;
                    return;
                case Keys.Apps:
                    if (index >= 0)
                    {
                        int y = index * RowHeight - _offset + RowHeight / 2;
                        MenuRequested?.Invoke(_items[index], new Point(Theme.S(60), Math.Max(0, Math.Min(Height - 1, y))));
                    }
                    e.Handled = true;
                    return;
                default:
                    base.OnKeyDown(e);
                    return;
            }
            if (count > 0)
            {
                target = Math.Max(0, Math.Min(count - 1, target));
                SelectIndex(target);
                EnsureIndexVisible(target);
            }
            e.Handled = true;
        }
    }

    internal sealed class FilTransferPanel : Control
    {
        private readonly Label _title;
        private readonly Label _summary;
        private readonly FlatButton[] _buttons;
        private readonly string[] _labels;
        private int _listTop;

        public FilTransferPanel(ToolTip tips)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Surface;
            _title = new Label { Text = "Danh sách truyền", Font = Theme.Heading, ForeColor = Theme.Text, BackColor = Theme.Surface, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
            _summary = new Label { Text = "", Font = Theme.Small, ForeColor = Theme.TextMuted, BackColor = Theme.Surface, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
            ConflictButton = new FlatButton { Kind = FlatKind.Secondary, Glyph = Glyphs.Copy, GlyphSize = 12f, ShowDropArrow = true };
            CancelButton = new FlatButton { Kind = FlatKind.Secondary, Glyph = Glyphs.Close, GlyphSize = 12f };
            CancelAllButton = new FlatButton { Kind = FlatKind.Secondary, Glyph = Glyphs.Stop, GlyphSize = 12f };
            ClearButton = new FlatButton { Kind = FlatKind.Secondary, Glyph = Glyphs.Delete, GlyphSize = 12f };
            _buttons = new[] { ConflictButton, CancelButton, CancelAllButton, ClearButton };
            _labels = new[] { "Khi trùng tên: Tự đổi tên", "Hủy", "Hủy tất cả", "Xóa danh sách" };
            for (int i = 0; i < _buttons.Length; i++)
            {
                _buttons[i].Text = _labels[i];
                _buttons[i].Font = Theme.Normal;
                Controls.Add(_buttons[i]);
            }
            tips.SetToolTip(ConflictButton, "Chọn cách xử lý khi nơi nhận đã có tệp trùng tên");
            tips.SetToolTip(CancelButton, "Hủy tệp đang chọn trong danh sách");
            tips.SetToolTip(CancelAllButton, "Hủy mọi tệp đang truyền và đang chờ");
            tips.SetToolTip(ClearButton, "Xóa các tệp đã xong khỏi danh sách");
            List = new FilTransferList();
            Controls.Add(_title);
            Controls.Add(_summary);
            Controls.Add(List);
        }

        public FilTransferList List { get; }

        public FlatButton ConflictButton { get; }

        public FlatButton CancelButton { get; }

        public FlatButton CancelAllButton { get; }

        public FlatButton ClearButton { get; }

        public void SetSummary(string text)
        {
            text = text ?? "";
            if (_summary.Text != text) _summary.Text = text;
        }

        public void SetConflictLabel(string label)
        {
            _labels[0] = label ?? "";
            PerformLayout();
            ConflictButton.Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int pad = Theme.S(12);
            int w = Width - 2 * pad;
            if (w <= 0 || Height <= 0) return;
            int buttonHeight = Theme.S(40);
            int gap = Theme.S(8);
            var widths = new int[_buttons.Length];
            int total = 0;
            for (int i = 0; i < _buttons.Length; i++)
            {
                widths[i] = FilCard.ButtonWidth(_buttons[i], _labels[i], false);
                total += widths[i] + (i > 0 ? gap : 0);
            }
            int titleWidth = TextRenderer.MeasureText(_title.Text, _title.Font).Width + Theme.S(10);
            int minSummary = Theme.S(170);
            int compactTotal = 0;
            for (int i = 0; i < _buttons.Length; i++) compactTotal += Theme.S(48) + (_buttons[i].ShowDropArrow ? Theme.S(14) : 0) + (i > 0 ? gap : 0);
            bool oneRow = titleWidth + minSummary + total + gap <= w;
            bool compactOneRow = !oneRow && Height < Theme.S(210) && titleWidth + Theme.S(60) + compactTotal + gap <= w;
            bool compact = compactOneRow || (!oneRow && total > w);
            oneRow = oneRow || compactOneRow;
            if (compact)
            {
                total = 0;
                for (int i = 0; i < _buttons.Length; i++)
                {
                    widths[i] = Theme.S(48) + (_buttons[i].ShowDropArrow ? Theme.S(14) : 0);
                    total += widths[i] + (i > 0 ? gap : 0);
                }
            }
            for (int i = 0; i < _buttons.Length; i++)
            {
                string text = compact ? "" : _labels[i];
                if (_buttons[i].Text != text) _buttons[i].Text = text;
            }
            int y = pad;
            if (oneRow)
            {
                _title.SetBounds(pad, y, titleWidth, buttonHeight);
                int x = pad + w - total;
                for (int i = 0; i < _buttons.Length; i++)
                {
                    _buttons[i].SetBounds(x, y, widths[i], buttonHeight);
                    x += widths[i] + gap;
                }
                _summary.SetBounds(pad + titleWidth, y, Math.Max(0, w - titleWidth - total - gap), buttonHeight);
                y += buttonHeight + Theme.S(8);
            }
            else
            {
                int rowHeight = Theme.S(30);
                _title.SetBounds(pad, y, Math.Min(titleWidth, w), rowHeight);
                _summary.SetBounds(pad + titleWidth, y, Math.Max(0, w - titleWidth), rowHeight);
                y += rowHeight + Theme.S(4);
                int x = pad;
                for (int i = 0; i < _buttons.Length; i++)
                {
                    _buttons[i].SetBounds(x, y, widths[i], buttonHeight);
                    x += widths[i] + gap;
                }
                y += buttonHeight + Theme.S(8);
            }
            _listTop = y;
            List.SetBounds(Theme.S(1), y, Math.Max(1, Width - Theme.S(2)), Math.Max(1, Height - y - Theme.S(8)));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            FilCard.Paint(e.Graphics, this, Theme.S(10));
            if (_listTop > 0)
            {
                using (var p = new Pen(Color.FromArgb(234, 237, 241))) e.Graphics.DrawLine(p, Theme.S(12), _listTop - 1, Width - Theme.S(12), _listTop - 1);
            }
        }
    }
}
