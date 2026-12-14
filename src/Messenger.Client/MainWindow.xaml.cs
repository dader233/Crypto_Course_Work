using System.Windows;
using Messenger.Client.ViewModels;

namespace Messenger.Client;

public partial class MainWindow : Window
{
    public MainWindow(AuthViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
