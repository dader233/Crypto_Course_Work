using System.Windows;
using Messenger.Client.ViewModels;

namespace Messenger.Client;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
