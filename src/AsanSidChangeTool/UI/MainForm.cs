using System.Windows.Forms;

namespace AsanSidChangeTool.UI
{
    internal sealed class MainForm : ToolForm
    {
        internal readonly PreSidPage Pre;
        internal readonly PostSidPage Post;
        internal readonly AsanTabs Tabs = new AsanTabs();

        internal MainForm(Operations ops) : base(ops, "SID 변경 보조 도구")
        {
            Pre = new PreSidPage(this);
            Post = new PostSidPage(this);
            Tabs.TabPages.Add(Page("1. SID 변경 전 준비", Pre.View));
            Tabs.TabPages.Add(Page("2. SID 변경 후 프린터 복구", Post.View));
            Body.Controls.Add(Tabs);
            Tabs.SelectedIndexChanged += delegate {
                if (Tabs.SelectedIndex == 1 && !Smoke) Post.Refresh();
            };
            ResumeLayout(true);
        }

        static TabPage Page(string title, Control contents)
        {
            var page = new TabPage(title) { BackColor = AsanTheme.CanvasBg,
                Padding = new Padding(10, 8, 10, 8), Font = AsanTheme.Base };
            LayoutKit.AddScrollable(page, contents);
            return page;
        }

        protected override void Reload()
        {
            if (Tabs.SelectedIndex == 1) Post.Refresh();
            else Pre.Refresh();
        }
    }
}
