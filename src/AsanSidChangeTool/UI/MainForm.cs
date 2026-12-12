using System;
using System.Windows.Forms;

namespace AsanSidChangeTool.UI
{
    internal sealed class MainForm : ToolForm
    {
        internal readonly PreSidPage Pre;
        internal readonly PostSidPage Post;
        internal readonly Button Before, After;
        bool post;

        internal MainForm(Operations ops) : base(ops, "SID 변경 사전·사후 보조 도구")
        {
            Before = LayoutKit.Button("1. 사전 작업   ·   부트로더 정리 → WinPE 부팅", delegate { Switch(false); }, true);
            After = LayoutKit.Button("2. 사후 작업   ·   SID 변경 후 프린터 복구", delegate { Switch(true); });
            Pre = new PreSidPage(this);
            Post = new PostSidPage(this);
            Post.View.Visible = false;
            Body.Controls.AddRange(new Control[] { Post.View, Pre.View, LayoutKit.Row(Before, After) });
            ResumeLayout(true);
        }

        void Switch(bool after)
        {
            if (post == after) return;
            post = after;
            Body.AutoScrollPosition = System.Drawing.Point.Empty;
            Pre.View.Visible = !after;
            Post.View.Visible = after;
            LayoutKit.Style(Before, !after);
            LayoutKit.Style(After, after);
            if (after && !Smoke) Post.Refresh();
        }

        protected override void Reload()
        {
            if (post) Post.Refresh();
            else Pre.Refresh();
        }
    }
}
