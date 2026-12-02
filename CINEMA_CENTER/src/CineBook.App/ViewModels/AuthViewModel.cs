using System.Collections.ObjectModel;
using System.Globalization;
using CineBook.Models;
using CineBook.Navigation;
using CineBook.Services;
using CineBook.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CineBook.ViewModels;

/// <summary>Trang Đăng nhập / Đăng ký (full cửa sổ, ẩn header).</summary>
public partial class AuthViewModel : ViewModelBase
{
    private readonly IAuthService _auth;
    private readonly INavigationService _nav;
    private readonly IToastService _toast;
    private readonly IMovieService _movies;

    public AuthViewModel(IAuthService auth, INavigationService nav, IToastService toast, IMovieService movies)
    {
        _auth = auth; _nav = nav; _toast = toast; _movies = movies;
    }

    public SignInFormViewModel SignIn { get; } = new();
    public SignUpFormViewModel SignUp { get; } = new();
    /// <summary>Phim dùng cho collage nền.</summary>
    public ObservableCollection<Movie> WallMovies { get; } = [];

    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private string? _serverError;

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        SelectedTab = parameter is AuthTab.SignUp ? 1 : 0;
        WallMovies.Clear();
        try
        {
            var nowShowing = await _movies.GetNowShowingAsync();
            var comingSoon = await _movies.GetComingSoonAsync();

            foreach (var m in nowShowing.Concat(comingSoon).DistinctBy(m => m.Id))
            {
                WallMovies.Add(m);
            }
        }
        catch { /* Không có phim: nền chỉ còn gradient */ }
    }
    partial void OnSelectedTabChanged(int value) => ServerError = null;

    [RelayCommand]
    private async Task SignInAsync()
    {
        ServerError = null;
        if (!SignIn.Validate()) return;
        IsBusy = true;
        try
        {
            var r = await _auth.SignInAsync(SignIn.Identity.Trim(), SignIn.Password);
            if (!r.Success) { ServerError = r.Error; return; }
            _toast.Show($"Xin chào, {r.User?.FullName}!", ToastKind.Success);
            LeaveAfterSuccess();
        }
        catch (Exception ex) { ServerError = "Không kết nối được máy chủ: " + ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SignUpAsync()
    {
        ServerError = null;
        if (!SignUp.Validate()) return;
        IsBusy = true;
        try
        {
            var birth = DateTime.ParseExact(SignUp.BirthDate.Trim(), "dd/MM/yyyy", CultureInfo.InvariantCulture);
            var r = await _auth.SignUpAsync(new SignUpRequest(SignUp.FullName.Trim(), SignUp.Email.Trim(), SignUp.Phone.Trim(), birth, SignUp.Password));
            if (!r.Success) { ServerError = r.Error; return; }
            _toast.Show("Đăng ký thành công, chào mừng bạn đến CineBook!", ToastKind.Success);
            LeaveAfterSuccess();
        }
        catch (Exception ex) { ServerError = "Không kết nối được máy chủ: " + ex.Message; }
        finally { IsBusy = false; }
    }

    private void LeaveAfterSuccess()
    {
        if (_nav.CanGoBack) _nav.GoBack(); else _nav.NavigateTo<HomeViewModel>();
    }

    [RelayCommand] private void BackHome() => _nav.NavigateTo<HomeViewModel>();
    [RelayCommand] private void GoSignUp() => SelectedTab = 1;
    [RelayCommand] private void GoSignIn() => SelectedTab = 0;

    [RelayCommand]
    private void Social(string provider)
        // Chỉ là UI. TODO-BACKEND: POST /api/auth/oauth/{provider} (OAuth2 code flow) → AuthResult.
        => _toast.Show($"Đăng nhập bằng {provider} chưa được hỗ trợ trong bản demo", ToastKind.Info);

    [RelayCommand]
    private void ForgotPassword()
        // TODO-BACKEND: POST /api/auth/forgot-password body {identity} → 204 (gửi OTP/email đặt lại)
        => _toast.Show("Chức năng quên mật khẩu sẽ có khi backend sẵn sàng", ToastKind.Info);
}
