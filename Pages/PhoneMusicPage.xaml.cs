using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace MetroTunes
{
    /// <summary>One artist, album or folder of the phone's music. Parameter: PhoneArgs.</summary>
    public sealed partial class PhoneMusicPage : Page
    {
        public PhoneMusicPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            var args = e.Parameter as PhoneArgs;
            View.Args = args;
            TitleText.Text = Ui.Lower(args?.Title ?? "local music");
        }
    }
}
