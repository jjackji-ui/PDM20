using System.Windows.Controls;
using PDM10.App.Services;

namespace PDM10.App.Views;

public partial class DtView : UserControl
{
    public DtView()
    {
        InitializeComponent();
        Root.DataContext = AppState.Instance;
    }
}
