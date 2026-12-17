using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LocalShot
{
    enum ToolKind
    {
        None,
        Pen,
        Arrow,
        Line,
        Rect,
        Text,
        Step,
        Pixel
    }

    enum DragKind
    {
        None,
        Select,
        Move,
        Resize,
        Shape
    }

    sealed class CaptureOverlay : Form
    {
        const int Grip = 7;

        readonly List<Annotation> items = new List<Annotation>();
        readonly Panel bar = new Panel();
        readonly TextBox editor = new TextBox();
        readonly Font textFont;
        readonly Font stepFont;
        readonly Button btnPen;
        readonly Button btnArrow;
        readonly Button btnLine;
        readonly Button btnRect;
        readonly Button btnText;
        readonly Button btnStep;
        readonly Button btnPixel;
        readonly Button btnCopy;
        readonly Button btnSave;
        readonly ToolTip tips = new ToolTip();
        readonly Timer savedTimer = new Timer();

        Bitmap source;
        Bitmap dimmed;
        Rectangle selection;
        Rectangle rubber;
        Rectangle startSelection;
        Point dragStart;
        DragKind dragKind;
        int resizeMask;
        int nextStep = 1;
        ToolKind tool = ToolKind.None;
        bool hasSelection;
        bool dragging;
        bool acting;
        Annotation preview;
        int lastEscapeTick;
        int lastEnterTick;
        int lastUndoTick;
        int suppressCopyUntil;
        Rectangle prevLive;
        Point barAnchor;
        IntPtr dimDc;
        IntPtr srcDc;
        IntPtr dimBmp;
        IntPtr srcBmp;
        IntPtr oldDim;
        IntPtr oldSrc;

        public CaptureOverlay()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Cursor = Cursors.Cross;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            textFont = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
            stepFont = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);

            float scale = 1f;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                if (g.DpiX > 96f)
                    scale = g.DpiX / 96f;
            }

            btnPen = MakeIcon("pen.png", "Карандаш", scale, delegate { SetTool(ToolKind.Pen); });
            btnArrow = MakeIcon("arrow.png", "Стрелка", scale, delegate { SetTool(ToolKind.Arrow); });
            btnLine = MakeIcon("line.png", "Линия", scale, delegate { SetTool(ToolKind.Line); });
            btnRect = MakeIcon("rect.png", "Рамка", scale, delegate { SetTool(ToolKind.Rect); });
            btnText = MakeIcon("text.png", "Текст", scale, delegate { SetTool(ToolKind.Text); });
            btnStep = MakeIcon("step.png", "Номер", scale, delegate { SetTool(ToolKind.Step); });
            btnPixel = MakeIcon("pixel.png", "Пиксели", scale, delegate { SetTool(ToolKind.Pixel); });
            btnCopy = MakeIcon("copy.png", "Копировать", scale, delegate { CopyAndClose(); });
            btnSave = MakeIcon("save.png", "Сохранить", scale, delegate { Save(); });
            Button btnCancel = MakeIcon("cancel.png", "Отмена", scale, delegate { CloseCapture(); });

            bar.AutoSize = true;
            bar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            bar.BackColor = Color.FromArgb(32, 32, 32);
            bar.Padding = new Padding(4);
            bar.Visible = false;
            FlowLayoutPanel flow = new FlowLayoutPanel();
            flow.AutoSize = true;
            flow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            flow.WrapContents = true;
            flow.MaximumSize = new Size((int)(720 * scale), (int)(120 * scale));
            flow.BackColor = bar.BackColor;
            flow.Margin = new Padding(0);
            flow.Controls.Add(btnPen);
            flow.Controls.Add(btnArrow);
            flow.Controls.Add(btnLine);
            flow.Controls.Add(btnRect);
            flow.Controls.Add(btnText);
            flow.Controls.Add(btnStep);
            flow.Controls.Add(btnPixel);
            flow.Controls.Add(btnCopy);
            flow.Controls.Add(btnSave);
            flow.Controls.Add(btnCancel);
            bar.Controls.Add(flow);
            Controls.Add(bar);

            editor.Visible = false;
            editor.Font = textFont;
            editor.BorderStyle = BorderStyle.FixedSingle;
            editor.BackColor = Color.FromArgb(20, 20, 20);
            editor.ForeColor = Color.White;
            editor.Width = 240;
            editor.Height = 36;
            editor.KeyDown += EditorKeyDown;
            Controls.Add(editor);

            savedTimer.Interval = 1200;
            savedTimer.Tick += delegate
            {
                savedTimer.Stop();
                tips.SetToolTip(btnSave, "Сохранить");
            };

            Bounds = SystemInformation.VirtualScreen;
        }

        public void Open()
        {
            if (Visible || acting)
                return;
            DisposeBitmaps();
            if (!GrabScreen())
                return;
            items.Clear();
            preview = null;
            hasSelection = false;
            dragging = false;
            dragKind = DragKind.None;
            nextStep = 1;
            tool = ToolKind.None;
            Highlight();
            editor.Visible = false;
            editor.Text = "";
            bar.Visible = false;
            Bounds = SystemInformation.VirtualScreen;
            Show();
            Bounds = SystemInformation.VirtualScreen;
            TopMost = true;
            Activate();
            Focus();
            prevLive = Rectangle.Empty;
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
            Invalidate();
        }

        public bool IsEditingText
        {
            get { return editor.Visible; }
        }

        public void Undo()
        {
            int now = Environment.TickCount;
            if (unchecked(now - lastUndoTick) < 40)
                return;
            lastUndoTick = now;
            if (!Visible || editor.Visible)
                return;
            if (dragging && dragKind == DragKind.Shape)
            {
                dragging = false;
                preview = null;
                dragKind = DragKind.None;
                Touch(Rectangle.Empty);
                prevLive = Rectangle.Empty;
                return;
            }
            if (items.Count == 0)
                return;
            items.RemoveAt(items.Count - 1);
            int maxStep = 0;
            for (int i = 0; i < items.Count; i++)
            {
                StepAnnotation step = items[i] as StepAnnotation;
                if (step != null && step.Number > maxStep)
                    maxStep = step.Number;
            }
            nextStep = maxStep + 1;
            if (hasSelection)
                Repaint(selection);
        }

        public void DoEscape()
        {
            int now = Environment.TickCount;
            if (unchecked(now - lastEscapeTick) < 60)
                return;
            lastEscapeTick = now;
            if (!Visible)
                return;
            if (editor.Visible)
            {
                CancelText();
                return;
            }
            if (dragging && dragKind == DragKind.Shape)
            {
                dragging = false;
                preview = null;
                dragKind = DragKind.None;
                Touch(Rectangle.Empty);
                prevLive = Rectangle.Empty;
                return;
            }
            CloseCapture();
        }

        public void DoEnter()
        {
            int now = Environment.TickCount;
            if (unchecked(now - lastEnterTick) < 60)
                return;
            lastEnterTick = now;
            if (!Visible || acting)
                return;
            if (editor.Visible)
            {
                CommitText();
                suppressCopyUntil = Environment.TickCount + 500;
                return;
            }
            if (unchecked(Environment.TickCount - suppressCopyUntil) < 0)
                return;
            CopyAndClose();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value)
                Bounds = SystemInformation.VirtualScreen;
            base.SetVisibleCore(value);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000008;
                cp.ExStyle |= 0x00000080;
                return cp;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                CloseCapture();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DisposeBitmaps();
            base.OnFormClosed(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.Z)
            {
                Undo();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Escape)
            {
                DoEscape();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Enter && !editor.Visible)
            {
                DoEnter();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || source == null)
            {
                base.OnMouseDown(e);
                return;
            }
            if (!editor.Focused)
                Focus();
            Point p = ClampClient(e.Location);
            int edge = hasSelection ? EdgeAt(p) : 0;
            bool inside = hasSelection && (selection.Contains(p) || edge != 0);

            if (!inside)
            {
                if (editor.Visible)
                    CancelText();
                if (hasSelection)
                    prevLive = selection;
                dragKind = DragKind.Select;
                dragStart = p;
                dragging = true;
                Cursor = Cursors.Cross;
                hasSelection = false;
                rubber = new Rectangle(p.X, p.Y, 0, 0);
                items.Clear();
                preview = null;
                nextStep = 1;
                bar.Visible = false;
                Touch(rubber);
                return;
            }

            if (tool == ToolKind.None)
            {
                startSelection = selection;
                dragStart = p;
                dragging = true;
                resizeMask = edge;
                dragKind = edge != 0 ? DragKind.Resize : DragKind.Move;
                return;
            }

            if (!selection.Contains(p))
                return;

            if (tool == ToolKind.Step)
            {
                items.Add(new StepAnnotation(p, nextStep, stepFont));
                nextStep++;
                Repaint(new Rectangle(p.X - 24, p.Y - 24, 48, 48));
                return;
            }
            if (tool == ToolKind.Text)
            {
                BeginText(p);
                return;
            }

            if (editor.Visible)
                CommitText();
            dragKind = DragKind.Shape;
            dragStart = RectUtil.ClampPoint(p, selection);
            startSelection = selection;
            dragging = true;
            if (tool == ToolKind.Pen)
            {
                PenAnnotation pen = new PenAnnotation();
                pen.Add(dragStart);
                preview = pen;
            }
            else
                preview = null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point p = ClampClient(e.Location);
            if (!dragging)
            {
                UpdateCursor(p);
                base.OnMouseMove(e);
                return;
            }
            if (dragKind == DragKind.Select)
            {
                rubber = RectUtil.Clamp(RectUtil.FromPoints(dragStart, p), ClientSize);
                Touch(rubber);
            }
            else if (dragKind == DragKind.Move)
            {
                int dx = p.X - dragStart.X;
                int dy = p.Y - dragStart.Y;
                selection = RectUtil.ClampMove(new Rectangle(
                    startSelection.X + dx,
                    startSelection.Y + dy,
                    startSelection.Width,
                    startSelection.Height), ClientSize);
                barAnchor = p;
                PositionBar();
                Touch(selection);
            }
            else if (dragKind == DragKind.Resize)
            {
                selection = RectUtil.Clamp(ResizeRect(startSelection, p, resizeMask), ClientSize);
                barAnchor = p;
                PositionBar();
                Touch(selection);
            }
            else if (dragKind == DragKind.Shape)
            {
                Point end = RectUtil.ClampPoint(p, selection);
                if (tool == ToolKind.Pen)
                {
                    PenAnnotation pen = preview as PenAnnotation;
                    if (pen == null)
                    {
                        pen = new PenAnnotation();
                        pen.Add(dragStart);
                        preview = pen;
                    }
                    pen.Add(end);
                    Touch(pen.Bounds());
                }
                else
                {
                    preview = new ShapeAnnotation(ShapeOf(tool), dragStart, end);
                    Touch(RectUtil.FromPoints(dragStart, end));
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging)
            {
                base.OnMouseUp(e);
                return;
            }
            dragging = false;
            if (dragKind == DragKind.Select)
            {
                Rectangle r = RectUtil.Clamp(RectUtil.FromPoints(dragStart, ClampClient(e.Location)), ClientSize);
                if (r.Width >= 4 && r.Height >= 4)
                {
                    selection = r;
                    hasSelection = true;
                    barAnchor = ClampClient(e.Location);
                    PositionBar();
                }
                else
                {
                    hasSelection = false;
                    bar.Visible = false;
                }
            }
            else if (dragKind == DragKind.Shape && preview != null && preview.IsBigEnough())
            {
                items.Add(preview);
            }
            preview = null;
            dragKind = DragKind.None;
            Touch(hasSelection ? selection : Rectangle.Empty);
            prevLive = Rectangle.Empty;
            UpdateCursor(ClampClient(e.Location));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (source == null || dimmed == null)
            {
                g.Clear(Color.Black);
                return;
            }
            Rectangle clip = e.ClipRectangle;
            Rectangle region;
            bool show;
            if (dragging && dragKind == DragKind.Select)
            {
                region = rubber;
                show = region.Width > 1 && region.Height > 1;
            }
            else
            {
                region = selection;
                show = hasSelection && region.Width > 1 && region.Height > 1;
            }

            bool blitted = false;
            if (dimDc != IntPtr.Zero && srcDc != IntPtr.Zero && clip.Width > 0 && clip.Height > 0)
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    BitBlt(hdc, clip.X, clip.Y, clip.Width, clip.Height, dimDc, clip.X, clip.Y, 0x00CC0020);
                    if (show)
                    {
                        Rectangle inter = Rectangle.Intersect(clip, region);
                        if (inter.Width > 0 && inter.Height > 0)
                            BitBlt(hdc, inter.X, inter.Y, inter.Width, inter.Height, srcDc, inter.X, inter.Y, 0x00CC0020);
                    }
                    blitted = true;
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            if (!blitted)
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(dimmed, clip, clip, GraphicsUnit.Pixel);
                if (show)
                {
                    Rectangle inter = Rectangle.Intersect(clip, region);
                    if (inter.Width > 0 && inter.Height > 0)
                        g.DrawImage(source, inter, inter, GraphicsUnit.Pixel);
                }
                g.CompositingMode = CompositingMode.SourceOver;
            }
            if (!show && preview == null)
                return;

            g.SetClip(clip);
            if (show)
            {
                g.SetClip(region, CombineMode.Intersect);
                DrawList(g, source);
                g.SetClip(clip);
                Rectangle border = region;
                if (border.Width > 1)
                    border.Width -= 1;
                if (border.Height > 1)
                    border.Height -= 1;
                using (Pen black = new Pen(Color.Black, 1f))
                using (Pen white = new Pen(Color.White, 1f))
                {
                    g.DrawRectangle(black, border);
                    Rectangle inner = border;
                    inner.Inflate(-1, -1);
                    if (inner.Width > 0 && inner.Height > 0)
                        g.DrawRectangle(white, inner);
                }
            }
            if (preview != null)
                preview.Draw(g, source);
        }

        void Touch(Rectangle area)
        {
            bool has = area.Width > 0 && area.Height > 0;
            bool had = prevLive.Width > 0 && prevLive.Height > 0;
            Rectangle dirty;
            if (has && had)
                dirty = Rectangle.Union(area, prevLive);
            else if (had)
                dirty = prevLive;
            else if (has)
                dirty = area;
            else
                return;
            prevLive = has ? area : Rectangle.Empty;
            Repaint(dirty);
        }

        void Repaint(Rectangle area)
        {
            area.Inflate(32, 32);
            area = Rectangle.Intersect(area, ClientRectangle);
            if (area.Width <= 0 || area.Height <= 0)
                return;
            Invalidate(area);
            Update();
        }

        void DrawList(Graphics g, Bitmap image)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is ShapeAnnotation && ((ShapeAnnotation)items[i]).Kind == ShapeKind.Pixel)
                    items[i].Draw(g, image);
            }
            for (int i = 0; i < items.Count; i++)
            {
                ShapeAnnotation shape = items[i] as ShapeAnnotation;
                if (shape != null && shape.Kind == ShapeKind.Pixel)
                    continue;
                items[i].Draw(g, image);
            }
        }

        bool GrabScreen()
        {
            Rectangle screen = SystemInformation.VirtualScreen;
            if (screen.Width < 2 || screen.Height < 2)
                return false;
            Bitmap fresh = new Bitmap(screen.Width, screen.Height);
            try
            {
                using (Graphics g = Graphics.FromImage(fresh))
                {
                    g.CopyFromScreen(screen.Left, screen.Top, 0, 0, screen.Size, CopyPixelOperation.SourceCopy);
                }
            }
            catch
            {
                fresh.Dispose();
                return false;
            }
            Bitmap dark = new Bitmap(fresh.Width, fresh.Height);
            using (Graphics g = Graphics.FromImage(dark))
            {
                g.DrawImageUnscaled(fresh, 0, 0);
                using (Brush shade = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
                    g.FillRectangle(shade, 0, 0, dark.Width, dark.Height);
            }
            source = fresh;
            dimmed = dark;
            BuildFastBuffers();
            return true;
        }

        void BuildFastBuffers()
        {
            FreeFastBuffers();
            try
            {
                IntPtr screen = GetDC(IntPtr.Zero);
                dimDc = CreateCompatibleDC(screen);
                srcDc = CreateCompatibleDC(screen);
                ReleaseDC(IntPtr.Zero, screen);
                dimBmp = dimmed.GetHbitmap();
                srcBmp = source.GetHbitmap();
                oldDim = SelectObject(dimDc, dimBmp);
                oldSrc = SelectObject(srcDc, srcBmp);
            }
            catch
            {
                FreeFastBuffers();
            }
        }

        void FreeFastBuffers()
        {
            if (dimDc != IntPtr.Zero)
            {
                SelectObject(dimDc, oldDim);
                DeleteObject(dimBmp);
                DeleteDC(dimDc);
                dimDc = IntPtr.Zero;
                dimBmp = IntPtr.Zero;
            }
            if (srcDc != IntPtr.Zero)
            {
                SelectObject(srcDc, oldSrc);
                DeleteObject(srcBmp);
                DeleteDC(srcDc);
                srcDc = IntPtr.Zero;
                srcBmp = IntPtr.Zero;
            }
        }

        void CopyAndClose()
        {
            if (!hasSelection || source == null || acting)
                return;
            if (editor.Visible)
                CommitText();
            acting = true;
            Bitmap shot = null;
            try
            {
                shot = Render();
                if (shot != null && ClipboardImage.TryCopy(shot))
                    CloseCapture();
            }
            catch
            {
            }
            finally
            {
                if (shot != null)
                    shot.Dispose();
                acting = false;
            }
        }

        void Save()
        {
            if (!hasSelection || source == null || acting)
                return;
            if (editor.Visible)
                CommitText();
            acting = true;
            Bitmap shot = null;
            try
            {
                shot = Render();
                if (shot == null)
                    return;
                ClipboardImage.SavePng(shot);
                tips.SetToolTip(btnSave, "Сохранено");
                savedTimer.Stop();
                savedTimer.Start();
            }
            catch
            {
                tips.SetToolTip(btnSave, "Ошибка");
                savedTimer.Stop();
                savedTimer.Start();
            }
            finally
            {
                if (shot != null)
                    shot.Dispose();
                acting = false;
            }
        }

        Bitmap Render()
        {
            Rectangle region = RectUtil.Clamp(selection, source.Size);
            if (region.Width < 1 || region.Height < 1)
                return null;
            Bitmap shot = new Bitmap(region.Width, region.Height);
            using (Graphics g = Graphics.FromImage(shot))
            {
                g.DrawImage(source, new Rectangle(0, 0, region.Width, region.Height), region, GraphicsUnit.Pixel);
                g.TranslateTransform(-region.X, -region.Y);
                g.SetClip(region);
                DrawList(g, source);
            }
            return shot;
        }

        void CloseCapture()
        {
            editor.Visible = false;
            editor.Text = "";
            bar.Visible = false;
            hasSelection = false;
            dragging = false;
            dragKind = DragKind.None;
            preview = null;
            items.Clear();
            prevLive = Rectangle.Empty;
            Hide();
            DisposeBitmaps();
        }

        void DisposeBitmaps()
        {
            FreeFastBuffers();
            if (source != null)
            {
                source.Dispose();
                source = null;
            }
            if (dimmed != null)
            {
                dimmed.Dispose();
                dimmed = null;
            }
        }

        void BeginText(Point p)
        {
            if (editor.Visible)
                CommitText();
            int room = selection.Right - p.X;
            if (room < 40)
                room = 40;
            if (room > 320)
                room = 320;
            editor.Width = room;
            editor.Location = p;
            editor.Text = "";
            editor.Visible = true;
            editor.BringToFront();
            editor.Focus();
        }

        void CommitText()
        {
            string text = editor.Text.Trim();
            Point origin = editor.Location;
            editor.Visible = false;
            editor.Text = "";
            if (text.Length > 0)
            {
                items.Add(new TextAnnotation(text, origin, textFont));
                Size size = TextRenderer.MeasureText(text, textFont);
                Repaint(new Rectangle(origin, size));
            }
            Focus();
        }

        void CancelText()
        {
            editor.Visible = false;
            editor.Text = "";
            Focus();
        }

        void EditorKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                CommitText();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                CancelText();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        void SetTool(ToolKind next)
        {
            if (tool == next)
                tool = ToolKind.None;
            else
                tool = next;
            if (tool != ToolKind.Text && editor.Visible)
                CommitText();
            Highlight();
            Cursor = tool == ToolKind.None ? Cursors.Default : Cursors.Cross;
            Focus();
        }

        void Highlight()
        {
            PaintButton(btnPen, tool == ToolKind.Pen);
            PaintButton(btnArrow, tool == ToolKind.Arrow);
            PaintButton(btnLine, tool == ToolKind.Line);
            PaintButton(btnRect, tool == ToolKind.Rect);
            PaintButton(btnText, tool == ToolKind.Text);
            PaintButton(btnStep, tool == ToolKind.Step);
            PaintButton(btnPixel, tool == ToolKind.Pixel);
        }

        static void PaintButton(Button button, bool active)
        {
            button.BackColor = active ? Color.FromArgb(196, 69, 54) : Color.FromArgb(58, 58, 58);
        }

        void PositionBar()
        {
            if (!hasSelection)
            {
                bar.Visible = false;
                return;
            }
            bar.Visible = true;
            bar.BringToFront();
            Size size = bar.PreferredSize;
            if (size.Width < 10)
                size = bar.Size;
            int gap = 10;
            Rectangle screen = ClientRectangle;
            Point[] outside = new Point[]
            {
                new Point(barAnchor.X - size.Width / 2, selection.Bottom + gap),
                new Point(barAnchor.X - size.Width / 2, selection.Top - size.Height - gap),
                new Point(selection.Right + gap, barAnchor.Y - size.Height / 2),
                new Point(selection.Left - size.Width - gap, barAnchor.Y - size.Height / 2)
            };
            for (int i = 0; i < outside.Length; i++)
            {
                Point spot = ClampTo(outside[i], size, screen);
                Rectangle box = new Rectangle(spot, size);
                if (Fits(box, screen) && !selection.IntersectsWith(box) && !box.Contains(barAnchor))
                {
                    bar.Location = spot;
                    return;
                }
            }

            int innerX = barAnchor.X + 14;
            int innerY = barAnchor.Y + 14;
            if (innerX + size.Width > selection.Right - 8)
                innerX = barAnchor.X - size.Width - 14;
            if (innerY + size.Height > selection.Bottom - 8)
                innerY = barAnchor.Y - size.Height - 14;
            int minX = selection.Left + 8;
            int minY = selection.Top + 8;
            int maxX = selection.Right - size.Width - 8;
            int maxY = selection.Bottom - size.Height - 8;
            if (maxX < minX)
                innerX = selection.Left + Math.Max(0, (selection.Width - size.Width) / 2);
            else
                innerX = Math.Max(minX, Math.Min(maxX, innerX));
            if (maxY < minY)
                innerY = selection.Top + Math.Max(0, (selection.Height - size.Height) / 2);
            else
                innerY = Math.Max(minY, Math.Min(maxY, innerY));
            bar.Location = new Point(innerX, innerY);
        }

        static bool Fits(Rectangle box, Rectangle screen)
        {
            return box.Left >= screen.Left && box.Top >= screen.Top
                && box.Right <= screen.Right && box.Bottom <= screen.Bottom
                && box.Width > 0 && box.Height > 0;
        }

        static Point ClampTo(Point origin, Size size, Rectangle screen)
        {
            int x = origin.X;
            int y = origin.Y;
            if (x < screen.Left)
                x = screen.Left;
            if (y < screen.Top)
                y = screen.Top;
            if (x + size.Width > screen.Right)
                x = screen.Right - size.Width;
            if (y + size.Height > screen.Bottom)
                y = screen.Bottom - size.Height;
            return new Point(x, y);
        }

        int EdgeAt(Point p)
        {
            Rectangle r = selection;
            bool l = Math.Abs(p.X - r.Left) <= Grip && p.Y >= r.Top - Grip && p.Y <= r.Bottom + Grip;
            bool right = Math.Abs(p.X - r.Right) <= Grip && p.Y >= r.Top - Grip && p.Y <= r.Bottom + Grip;
            bool t = Math.Abs(p.Y - r.Top) <= Grip && p.X >= r.Left - Grip && p.X <= r.Right + Grip;
            bool b = Math.Abs(p.Y - r.Bottom) <= Grip && p.X >= r.Left - Grip && p.X <= r.Right + Grip;
            int mask = 0;
            if (l) mask |= 1;
            if (right) mask |= 2;
            if (t) mask |= 4;
            if (b) mask |= 8;
            return mask;
        }

        void UpdateCursor(Point p)
        {
            if (!hasSelection || tool != ToolKind.None)
            {
                Cursor = Cursors.Cross;
                return;
            }
            int edge = EdgeAt(p);
            if (edge == 5 || edge == 10)
                Cursor = Cursors.SizeNWSE;
            else if (edge == 6 || edge == 9)
                Cursor = Cursors.SizeNESW;
            else if (edge == 1 || edge == 2)
                Cursor = Cursors.SizeWE;
            else if (edge == 4 || edge == 8)
                Cursor = Cursors.SizeNS;
            else
                Cursor = Cursors.Default;
        }

        static Rectangle ResizeRect(Rectangle start, Point p, int mask)
        {
            int x = start.X;
            int y = start.Y;
            int right = start.Right;
            int bottom = start.Bottom;
            if ((mask & 1) != 0)
                x = p.X;
            if ((mask & 2) != 0)
                right = p.X;
            if ((mask & 4) != 0)
                y = p.Y;
            if ((mask & 8) != 0)
                bottom = p.Y;
            return RectUtil.FromPoints(new Point(x, y), new Point(right, bottom));
        }

        Point ClampClient(Point p)
        {
            int x = p.X;
            int y = p.Y;
            if (x < 0) x = 0;
            if (y < 0) y = 0;
            if (x >= ClientSize.Width) x = Math.Max(0, ClientSize.Width - 1);
            if (y >= ClientSize.Height) y = Math.Max(0, ClientSize.Height - 1);
            return new Point(x, y);
        }

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, int rop);

        static ShapeKind ShapeOf(ToolKind kind)
        {
            if (kind == ToolKind.Line) return ShapeKind.Line;
            if (kind == ToolKind.Rect) return ShapeKind.Rect;
            if (kind == ToolKind.Pixel) return ShapeKind.Pixel;
            return ShapeKind.Arrow;
        }

        Button MakeIcon(string file, string tip, float scale, EventHandler click)
        {
            Button button = new Button();
            button.Text = "";
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = Color.FromArgb(43, 43, 43);
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(70, 70, 70);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(110, 110, 110);
            int side = (int)(36 * scale);
            button.Size = new Size(side, side);
            button.Margin = new Padding(2);
            button.TabStop = false;
            button.ImageAlign = ContentAlignment.MiddleCenter;
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons", file);
            if (File.Exists(path))
                button.Image = Image.FromFile(path);
            tips.SetToolTip(button, tip);
            button.Click += click;
            return button;
        }
    }
}
