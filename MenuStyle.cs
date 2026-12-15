using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AstraPrompt
{
    internal enum Glyph { Context, Undo, Model, Reason, Spark, Brief, Layers, Code, Science, Book, Write, Custom, Settings, Exit }

    internal sealed class MenuEntry : ToolStripMenuItem
    {
        internal readonly Glyph Icon;
        internal readonly string Label, Detail;
        internal MenuEntry(string label, Glyph icon, EventHandler click=null, string detail=null)
            : base(detail==null ? label : label+"  ·  "+detail,null,click)
        {
            Icon=icon;
            Label=label;
            Detail=detail;
        }
    }

    // 保留 WinForms 的键盘、子菜单、选中状态和无障碍信息，只接管外观。
    internal sealed class MenuStyle : ToolStripRenderer, IDisposable
    {
        internal static readonly Glyph[] ModeIcons={ Glyph.Spark,Glyph.Brief,Glyph.Layers,Glyph.Code,
            Glyph.Science,Glyph.Book,Glyph.Write,Glyph.Custom };
        private static readonly Color Teal=Color.FromArgb(0,111,94), Muted=Color.FromArgb(95,109,122),
            Faint=Color.FromArgb(159,169,178), Line=Color.FromArgb(229,234,236);
        private const TextFormatFlags Flags=TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        private Font normal, strong, detail;
        private float scale;
        private int row;
        private int Px(float value) { return (int)Math.Round(value*scale); }

        internal void Apply(ContextMenuStrip menu,int dpi,int screenHeight)
        {
            if (SystemInformation.HighContrast)
            {
                menu.SizeChanged-=RoundCorners;
                menu.RenderMode=ToolStripRenderMode.System;
                menu.MinimumSize=menu.MaximumSize=Size.Empty;
                menu.ShowCheckMargin=true;
                menu.Region=null;
                return;
            }
            if (scale!=dpi/96f)
            {
                scale=dpi/96f;
                Dispose();
                normal=new Font("Microsoft YaHei UI",14.5f*scale,FontStyle.Regular,GraphicsUnit.Pixel);
                strong=new Font("Microsoft YaHei UI",14.5f*scale,FontStyle.Bold,GraphicsUnit.Pixel);
                detail=new Font("Microsoft YaHei UI",13f*scale,FontStyle.Regular,GraphicsUnit.Pixel);
            }
            row=Math.Max(Px(25),Math.Min(Px(32),(screenHeight-Px(90))/14));
            StyleMenu(menu,true);
        }

        private void StyleMenu(ToolStripDropDownMenu menu,bool main)
        {
            menu.SuspendLayout();
            menu.Renderer=this;
            menu.ShowImageMargin=menu.ShowCheckMargin=false;
            menu.BackColor=Color.White;
            menu.Font=normal;
            int width=Px(main ? 224 : 158);
            if (!main)
                foreach (ToolStripItem item in menu.Items)
                    width=Math.Max(width,Math.Min(Px(360),TextRenderer.MeasureText(item.Text,strong).Width+Px(52)));
            menu.MinimumSize=menu.MaximumSize=new Size(width,0);
            foreach (ToolStripItem item in menu.Items)
            {
                item.AutoSize=false;
                item.Margin=new Padding(0,item==menu.Items[0] ? Px(5) : 0,0,item==menu.Items[menu.Items.Count-1] ? Px(5) : 0);
                item.Size=new Size(width,item is ToolStripSeparator ? Px(11) : row);
                var parent=item as ToolStripMenuItem;
                if (parent!=null && parent.HasDropDownItems) StyleMenu((ToolStripDropDownMenu)parent.DropDown,false);
            }
            menu.SizeChanged-=RoundCorners;
            menu.SizeChanged+=RoundCorners;
            menu.ResumeLayout(true);
            RoundCorners(menu,EventArgs.Empty);
        }

        private static GraphicsPath Rounded(RectangleF rect,float radius)
        {
            var path=new GraphicsPath();
            float d=Math.Min(2*radius,Math.Min(rect.Width,rect.Height));
            path.AddArc(rect.Left,rect.Top,d,d,180,90);
            path.AddArc(rect.Right-d,rect.Top,d,d,270,90);
            path.AddArc(rect.Right-d,rect.Bottom-d,d,d,0,90);
            path.AddArc(rect.Left,rect.Bottom-d,d,d,90,90);
            path.CloseFigure();
            return path;
        }

        private void RoundCorners(object sender,EventArgs e)
        {
            var menu=(ToolStrip)sender;
            if (menu.Width<2 || menu.Height<2) return;
            using (var path=Rounded(menu.ClientRectangle,Px(12))) menu.Region=new Region(path);
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Color.White);
        }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            using (var path=Rounded(new RectangleF(.5f,.5f,e.ToolStrip.Width-1,e.ToolStrip.Height-1),Px(12)))
            using (var p=new Pen(Color.FromArgb(209,219,222))) e.Graphics.DrawPath(p,path);
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y=e.Item.Height/2;
            using (var pen=new Pen(Line)) e.Graphics.DrawLine(pen,Px(15),y,e.Item.Width-Px(15),y);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            if (!(e.Item is ToolStripMenuItem)) base.OnRenderArrow(e);
        }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var item=(ToolStripMenuItem)e.Item;
            var entry=item as MenuEntry;
            bool hot=item.Enabled && (item.Selected || item.Pressed);
            bool exit=entry!=null && entry.Icon==Glyph.Exit && hot;
            int w=item.Width,h=item.Height,mid=h/2;
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            if (hot || item.Checked)
            {
                var fill=item.Checked ? (hot ? Color.FromArgb(208,242,232) : Color.FromArgb(226,247,240)) :
                    exit ? Color.FromArgb(255,240,239) : Color.FromArgb(242,245,247);
                using (var path=Rounded(new RectangleF(Px(6),0,w-Px(12),h),Px(7)))
                using (var brush=new SolidBrush(fill)) g.FillPath(brush,path);
            }
            var ink=!item.Enabled ? Faint : item.Checked ? Teal : exit ? Color.FromArgb(182,54,51) : Review.Ink;
            var secondary=!item.Enabled ? Faint : item.Checked || exit ? ink : Muted;
            int x=Px(entry==null ? 16 : 42), end=w-Px(35);
            if (entry!=null)
            {
                DrawGlyph(g,entry.Icon,secondary,Px(15),mid-Px(9),Px(18));
                if (entry.Detail!=null)
                {
                    int left=x+Px(38);
                    TextRenderer.DrawText(g,entry.Detail,detail,new Rectangle(left,0,end-left,h),secondary,Flags|TextFormatFlags.Right);
                    end=left;
                }
            }
            TextRenderer.DrawText(g,entry==null ? item.Text : entry.Label,item.Checked ? strong : normal,
                new Rectangle(x,0,end-x,h),ink,Flags);
            int cx=w-Px(21);
            using (var pen=new Pen(secondary,1.6f*scale) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
            {
                if (item.Checked) g.DrawLines(pen,new[]{new Point(cx-Px(5),mid),new Point(cx-Px(2),mid+Px(3)),new Point(cx+Px(5),mid-Px(4))});
                else if (item.HasDropDownItems) g.DrawLines(pen,new[]{new Point(cx-Px(2),mid-Px(4)),new Point(cx+Px(2),mid),new Point(cx-Px(2),mid+Px(4))});
            }
        }

        // 在 20 × 20 的坐标系里绘制线形图标，不依赖系统图标字体。
        private static void DrawGlyph(Graphics g,Glyph icon,Color color,int x,int y,int size)
        {
            var state=g.Save();
            g.TranslateTransform(x,y);
            g.ScaleTransform(size/20f,size/20f);
            using (var p=new Pen(color,1.55f) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
            {
                switch (icon)
                {
                    case Glyph.Context:
                        using (var bubble=Rounded(new Rectangle(2,3,16,12),3)) g.DrawPath(p,bubble);
                        g.DrawLines(p,new[]{new Point(5,15),new Point(5,18),new Point(9,15)});
                        g.DrawLine(p,7,9,13,9); g.DrawLine(p,10,6,10,12); break;
                    case Glyph.Undo:
                        g.DrawLines(p,new[]{new Point(7,3),new Point(2,8),new Point(7,13)});
                        g.DrawLine(p,3,8,13,8); g.DrawArc(p,9,8,9,9,270,180); g.DrawLine(p,13,17,9,17); break;
                    case Glyph.Model:
                        g.DrawPolygon(p,new[]{new Point(10,1),new Point(18,5),new Point(18,14),new Point(10,19),new Point(2,14),new Point(2,5)});
                        g.DrawLines(p,new[]{new Point(2,5),new Point(10,10),new Point(18,5)}); g.DrawLine(p,10,10,10,19); break;
                    case Glyph.Reason:
                        g.DrawArc(p,4,2,12,12,135,270);
                        g.DrawLines(p,new[]{new Point(6,12),new Point(8,15),new Point(12,15),new Point(14,12)});
                        g.DrawLine(p,9,18,11,18); break;
                    case Glyph.Spark:
                        g.DrawPolygon(p,new[]{new Point(8,3),new Point(10,9),new Point(16,11),new Point(10,13),new Point(8,19),new Point(6,13),new Point(1,11),new Point(6,9)});
                        g.DrawLine(p,13,4,19,4); g.DrawLine(p,16,1,16,7); break;
                    case Glyph.Brief:
                        g.DrawLine(p,3,5,17,5); g.DrawLine(p,3,10,14,10); g.DrawLine(p,3,15,10,15); break;
                    case Glyph.Layers:
                        g.DrawPolygon(p,new[]{new Point(10,2),new Point(19,6),new Point(10,10),new Point(1,6)});
                        for (int i=10;i<=14;i+=4) g.DrawLines(p,new[]{new Point(2,i),new Point(10,i+4),new Point(18,i)}); break;
                    case Glyph.Code:
                        g.DrawLines(p,new[]{new Point(5,6),new Point(1,10),new Point(5,14)});
                        g.DrawLines(p,new[]{new Point(15,6),new Point(19,10),new Point(15,14)});
                        g.DrawLine(p,12,3,8,17); break;
                    case Glyph.Science:
                        g.DrawLine(p,6,2,14,2);
                        g.DrawLines(p,new[]{new Point(8,2),new Point(8,8),new Point(2,17),new Point(18,17),new Point(12,8),new Point(12,2)});
                        g.DrawLine(p,6,12,14,12); break;
                    case Glyph.Book:
                        g.DrawPolygon(p,new[]{new Point(1,4),new Point(6,4),new Point(10,6),new Point(14,4),new Point(19,4),new Point(19,15),
                            new Point(14,15),new Point(10,17),new Point(6,15),new Point(1,15)});
                        g.DrawLine(p,10,6,10,17); break;
                    case Glyph.Write:
                        g.DrawPolygon(p,new[]{new Point(3,13),new Point(14,2),new Point(18,6),new Point(7,17),new Point(2,18)});
                        g.DrawLine(p,11,5,15,9); g.DrawLine(p,11,18,18,18); break;
                    case Glyph.Custom:
                        for (int i=0;i<3;i++)
                        {
                            int cy=4+6*i,cx=i==1 ? 13 : 7;
                            g.DrawLine(p,2,cy,cx-2,cy); g.DrawLine(p,cx+2,cy,18,cy); g.DrawEllipse(p,cx-2,cy-2,4,4);
                        }
                        break;
                    case Glyph.Settings:
                        g.DrawEllipse(p,3,3,14,14); g.DrawEllipse(p,7,7,6,6);
                        g.TranslateTransform(10,10);
                        for (int i=0;i<8;i++) { g.DrawLine(p,0,7,0,9); g.RotateTransform(45); }
                        break;
                    case Glyph.Exit:
                        g.DrawArc(p,2.5f,3,15,15,-52,284); g.DrawLine(p,10,1,10,10); break;
                }
            }
            g.Restore(state);
        }

        public void Dispose()
        {
            if (normal!=null) { normal.Dispose(); strong.Dispose(); detail.Dispose(); }
        }
    }
}
