using System.Windows;
using PDM10.App.ViewModels;

namespace PDM10.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }
}