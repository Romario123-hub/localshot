using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace LocalShot
{
    abstract class Annotation
    {
        public abstract void Draw(Graphics g, Snapshot shot);
        public virtual bool IsBigEnough()
        {
            return true;
        }

        public virtual void Release()
        {
        }
    }

    enum ShapeKind
    {
        Arrow,
        Line,
        Rect,
        Pixel
    }

    sealed class ShapeAnnotation : Annotation
    {
        public ShapeKind Kind;
        public Point A;
        public Point B;

        public ShapeAnnotation(ShapeKind kind, Point a, Point b)
        {
            Kind = kind;
            A = a;
            B = b;
        }

        public override bool IsBigEnough()
        {
            int dx = A.X - B.X;
            int dy = A.Y - B.Y;
            if (Kind == ShapeKind.Rect || Kind == ShapeKind.Pixel)
                return Math.Abs(dx) >= 4 && Math.Abs(dy) >= 4;
            return dx * dx + dy * dy >= 16;
        }

        public override void Draw(Graphics g, Snapshot shot)
        {
            if (Kind == ShapeKind.Pixel)
            {
                DrawPixel(g, shot, RectUtil.FromPoints(A, B));
                return;
            }

            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Color.FromArgb(255, 59, 48), 4f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (Kind == ShapeKind.Rect)
                {
                    Rectangle r = RectUtil.FromPoints(A, B);
                    if (r.Width > 0 && r.Height > 0)
                        g.DrawRectangle(pen, r);
                }
                else
                {
                    g.DrawLine(pen, A, B);
                    if (Kind == ShapeKind.Arrow)
                        DrawHead(g, pen, A, B);
                }
            }
            g.SmoothingMode = old;
        }

        // Уменьшенная копия области считается один раз и хранится, пока область не изменилась.
        Bitmap pixelCache;
        Rectangle pixelArea;

        public override void Release()
        {
            if (pixelCache != null)
            {
                pixelCache.Dispose();
                pixelCache = null;
            }
        }

        void DrawPixel(Graphics g, Snapshot shot, Rectangle area)
        {
            if (shot == null)
                return;
            area = Rectangle.Intersect(area, new Rectangle(Point.Empty, shot.Size));
            if (area.Width < 2 || area.Height < 2)
                return;
            if (pixelCache == null || pixelArea != area)
            {
                Release();
                Bitmap source = shot.Bitmap;
                if (source == null)
                    return;
                int bw = Math.Max(1, area.Width / 14);
                int bh = Math.Max(1, area.Height / 14);
                Bitmap small = new Bitmap(bw, bh);
                using (Graphics sg = Graphics.FromImage(small))
                {
                    sg.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    sg.DrawImage(source, new Rectangle(0, 0, bw, bh), area, GraphicsUnit.Pixel);
                }
                pixelCache = small;
                pixelArea = area;
            }
            InterpolationMode old = g.InterpolationMode;
            PixelOffsetMode oldOffset = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(pixelCache, area);
            g.InterpolationMode = old;
            g.PixelOffsetMode = oldOffset;
        }

        static void DrawHead(Graphics g, Pen pen, Point from, Point to)
        {
            double ang = Math.Atan2(to.Y - from.Y, to.X - from.X);
            double len = 18;
            double spread = 0.42;
            Point p1 = new Point(
                (int)Math.Round(to.X - len * Math.Cos(ang - spread)),
                (int)Math.Round(to.Y - len * Math.Sin(ang - spread)));
            Point p2 = new Point(
                (int)Math.Round(to.X - len * Math.Cos(ang + spread)),
                (int)Math.Round(to.Y - len * Math.Sin(ang + spread)));
            g.DrawLine(pen, to, p1);
            g.DrawLine(pen, to, p2);
        }
    }

    sealed class PenAnnotation : Annotation
    {
        public readonly List<Point> Points = new List<Point>();

        public void Add(Point point)
        {
            if (Points.Count > 0)
            {
                Point last = Points[Points.Count - 1];
                int dx = last.X - point.X;
                int dy = last.Y - point.Y;
                if (dx * dx + dy * dy < 4)
                    return;
            }
            Points.Add(point);
        }

        public Rectangle Bounds()
        {
            if (Points.Count == 0)
                return Rectangle.Empty;
            int left = Points[0].X;
            int top = Points[0].Y;
            int right = left;
            int bottom = top;
            for (int i = 1; i < Points.Count; i++)
            {
                if (Points[i].X < left) left = Points[i].X;
                if (Points[i].Y < top) top = Points[i].Y;
                if (Points[i].X > right) right = Points[i].X;
                if (Points[i].Y > bottom) bottom = Points[i].Y;
            }
            return new Rectangle(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        }

        public override bool IsBigEnough()
        {
            if (Points.Count < 2)
                return false;
            Point first = Points[0];
            for (int i = 1; i < Points.Count; i++)
            {
                int dx = Points[i].X - first.X;
                int dy = Points[i].Y - first.Y;
                if (dx * dx + dy * dy >= 16)
                    return true;
            }
            return false;
        }

        public override void Draw(Graphics g, Snapshot shot)
        {
            if (Points.Count < 2)
                return;
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Color.FromArgb(255, 59, 48), 4f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, Points.ToArray());
            }
            g.SmoothingMode = old;
        }
    }

    sealed class TextAnnotation : Annotation
    {
        public string Text;
        public Point Origin;
        public Font Font;

        public TextAnnotation(string text, Point origin, Font font)
        {
            Text = text;
            Origin = origin;
            Font = font;
        }

        public override void Draw(Graphics g, Snapshot shot)
        {
            if (string.IsNullOrEmpty(Text))
                return;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (Brush shadow = new SolidBrush(Color.FromArgb(210, 0, 0, 0)))
            using (Brush brush = new SolidBrush(Color.White))
            {
                g.DrawString(Text, Font, shadow, Origin.X + 1, Origin.Y + 1);
                g.DrawString(Text, Font, brush, Origin);
            }
        }
    }

    sealed class StepAnnotation : Annotation
    {
        public Point Center;
        public int Number;
        public Font Font;

        public StepAnnotation(Point center, int number, Font font)
        {
            Center = center;
            Number = number;
            Font = font;
        }

        public override void Draw(Graphics g, Snapshot shot)
        {
            const int radius = 15;
            Rectangle box = new Rectangle(Center.X - radius, Center.Y - radius, radius * 2, radius * 2);
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Brush fill = new SolidBrush(Color.FromArgb(255, 59, 48)))
            using (Pen ring = new Pen(Color.White, 2f))
            using (Brush text = new SolidBrush(Color.White))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                g.FillEllipse(fill, box);
                g.DrawEllipse(ring, box);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.DrawString(Number.ToString(), Font, text, box, format);
            }
            g.SmoothingMode = old;
        }
    }

    static class RectUtil
    {
        public static Rectangle FromPoints(Point a, Point b)
        {
            int x = Math.Min(a.X, b.X);
            int y = Math.Min(a.Y, b.Y);
            return new Rectangle(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        }

        public static Rectangle Normalize(Rectangle r)
        {
            int x = r.X;
            int y = r.Y;
            int w = r.Width;
            int h = r.Height;
            if (w < 0)
            {
                x = r.X + w;
                w = -w;
            }
            if (h < 0)
            {
                y = r.Y + h;
                h = -h;
            }
            return new Rectangle(x, y, w, h);
        }

        public static Rectangle Clamp(Rectangle r, Size bounds)
        {
            r = Normalize(r);
            if (r.X < 0)
            {
                r.Width += r.X;
                r.X = 0;
            }
            if (r.Y < 0)
            {
                r.Height += r.Y;
                r.Y = 0;
            }
            if (r.Right > bounds.Width)
                r.Width = bounds.Width - r.X;
            if (r.Bottom > bounds.Height)
                r.Height = bounds.Height - r.Y;
            if (r.Width < 0)
                r.Width = 0;
            if (r.Height < 0)
                r.Height = 0;
            return r;
        }

        public static Rectangle ClampMove(Rectangle r, Size bounds)
        {
            if (r.Width > bounds.Width)
                r.Width = bounds.Width;
            if (r.Height > bounds.Height)
                r.Height = bounds.Height;
            if (r.X < 0)
                r.X = 0;
            if (r.Y < 0)
                r.Y = 0;
            if (r.Right > bounds.Width)
                r.X = bounds.Width - r.Width;
            if (r.Bottom > bounds.Height)
                r.Y = bounds.Height - r.Height;
            return r;
        }

        public static Point ClampPoint(Point p, Rectangle box)
        {
            int x = p.X;
            int y = p.Y;
            if (x < box.Left) x = box.Left;
            if (y < box.Top) y = box.Top;
            if (x > box.Right) x = box.Right;
            if (y > box.Bottom) y = box.Bottom;
            return new Point(x, y);
        }
    }
}
