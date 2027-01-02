using System.Linq;
using System.Windows;

namespace TaskStack
{
    /// <summary>Asks what to leave on the taskbar when a group is deleted.</summary>
    internal partial class DeleteWindow : Window
    {
        /// <summary>True to give the apps their own buttons again.</summary>
        public bool Split { get; private set; }

        public DeleteWindow(Group g)
        {
            InitializeComponent();
            Theme.Follow(this);
            Ask.Text = "Delete \u201C" + (string.IsNullOrWhiteSpace(g.Name) ? "Unnamed group" : g.Name) + "\u201D?";
            if (g.Members.Count == 0) { SplitButton.Visibility = Visibility.Collapsed; NothingButton.Margin = SplitButton.Margin; }
            SplitNote.Text = g.Members.Count == 1 ? g.Members[0].Name + " gets its own button again." : "Its " + g.Members.Count + " apps get their own buttons again.";
            System.Windows.Automation.AutomationProperties.SetName(SplitButton, "Split into separate icons. " + SplitNote.Text);
            System.Windows.Automation.AutomationProperties.SetName(NothingButton, "Leave no icons");
            SplitButton.Click += (s, e) => { Split = true; DialogResult = true; };
            NothingButton.Click += (s, e) => DialogResult = true;
            Loaded += (s, e) => (SplitButton.IsVisible ? SplitButton : NothingButton).Focus();
        }
    }
}
