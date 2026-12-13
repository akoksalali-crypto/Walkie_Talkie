namespace IPTalker.Mobile;

public partial class App : Application
{
    public App(MainPage mainPage)
    {
        InitializeComponent();
        MainPage = new NavigationPage(mainPage)
        {
            BarBackgroundColor = Color.FromArgb("#22222C"),
            BarTextColor = Colors.White
        };
    }
}
