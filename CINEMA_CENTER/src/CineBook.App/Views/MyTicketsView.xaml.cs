using System.Windows.Controls;
using System.Windows.Input;
using CineBook.ViewModels;

namespace CineBook.Views;

public partial class MyTicketsView : UserControl
{
    public MyTicketsView()
    {
        InitializeComponent();
        // Mở vé thì đưa tiêu điểm vào nút Đóng; Esc đóng lại.
        CloseTicketButton.IsVisibleChanged += (_, e) => { if (e.NewValue is true) CloseTicketButton.Focus(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || DataContext is not MyTicketsViewModel { IsTicketOpen: true } vm) return;
            vm.CloseTicketCommand.Execute(null);
            e.Handled = true;
        };
    }
}
