using System.Windows;
using Rewound.App.ViewModels;

namespace Rewound.App.Views;

public partial class FriendsView : System.Windows.Controls.UserControl
{
    public FriendsView()
    {
        InitializeComponent();
        // Leaving the page closes the share panel, like on the Rewind page.
        Unloaded += (_, _) =>
        {
            if (DataContext is FriendsViewModel { Share.IsOpen: true } vm) vm.Share.CloseCommand.Execute(null);
        };
    }
}
