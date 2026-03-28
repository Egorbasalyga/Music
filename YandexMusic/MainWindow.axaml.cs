using Avalonia.Controls;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Yandex.Music.Api;
using Yandex.Music.Api.Common;
using NetCoreAudio;
using System.Linq;
using Avalonia.Interactivity;
using System.Reflection;

namespace YandexMusic;

public partial class MainWindow : Window
{
    private readonly YandexMusicApi _api;
    private AuthStorage _storage;
    private readonly Player _player;
    private string? _currentAuthUrl;
    private const string TokenFile = "token.txt";

    public MainWindow()
    {
        InitializeComponent();
        _api = new YandexMusicApi();
        _storage = new AuthStorage();
        _player = new Player();
        
        // Отладочный вывод структуры API
        Console.WriteLine("\n--- API STRUCTURE ---");
        foreach (var prop in _api.GetType().GetProperties()) {
            Console.WriteLine($"Property: {prop.Name} ({prop.PropertyType.Name})");
        }
        Console.WriteLine("---------------------\n");

        _ = InitializeAppAsync();
    }

    private async Task InitializeAppAsync()
    {
        if (LoadToken())
        {
            try 
            {
                StatusText.Text = "Проверка сессии...";
                // Пытаемся найти метод получения статуса динамически
                object? result = null;
                
                // Пробуем разные варианты путей к статусу аккаунта
                var possiblePaths = new[] { "Account", "User", "AccountStatus" };
                foreach (var path in possiblePaths) {
                    var p = _api.GetType().GetProperty(path);
                    if (p != null) {
                        var subApi = p.GetValue(_api);
                        if (subApi != null) {
                            var method = subApi.GetType().GetMethod("GetStatusAsync") ?? subApi.GetType().GetMethod("GetAsync");
                            if (method != null) {
                                Console.WriteLine($"Вызываю {path}.{method.Name}...");
                                var task = (Task)method.Invoke(subApi, new object[] { _storage })!;
                                await task;
                                result = task.GetType().GetProperty("Result")?.GetValue(task);
                                if (result != null) break;
                            }
                        }
                    }
                }

                StatusText.Text = "Сессия восстановлена! Запускаю Волну...";
                StatusText.Foreground = Avalonia.Media.Brushes.Green;
                await PlayMyWaveAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Не удалось автоматически оживить сессию. Пробуем играть так или переавторизуемся.");
                LogDetailedError(ex, "Auth Check");
            }
        }
        else
        {
            await StartAuthProcessAsync();
        }
    }

    private async Task StartAuthProcessAsync()
    {
        try
        {
            StatusText.Text = "Запрос ссылки у Яндекса...";
            _currentAuthUrl = await _api.User.GetAuthQRLinkAsync(_storage);
            
            if (!string.IsNullOrEmpty(_currentAuthUrl))
            {
                OpenBrowser(_currentAuthUrl);
                StatusText.Text = "АВТОРИЗУЙСЯ В БРАУЗЕРЕ И НАЖМИ ПОДТВЕРДИТЬ";
                AuthButton.IsVisible = true;
                
                if (await WaitForAuthAsync())
                {
                    StatusText.Text = "УСПЕХ! Токен сохранен.";
                    StatusText.Foreground = Avalonia.Media.Brushes.Green;
                    AuthButton.IsVisible = false;
                    SaveToken();
                    await Task.Delay(1000);
                    // После успешной авторизации через QR данные пользователя уже должны быть в storage
                    await PlayMyWaveAsync();
                }
            }
        }
        catch (Exception ex) 
        { 
            LogDetailedError(ex, "Login");
        }
    }

    private void SaveToken()
    {
        try { if (_storage.Token != null) File.WriteAllText(TokenFile, _storage.Token); } catch { }
    }

    private bool LoadToken()
    {
        try
        {
            if (File.Exists(TokenFile))
            {
                string token = File.ReadAllText(TokenFile).Trim();
                if (!string.IsNullOrEmpty(token))
                {
                    _storage = new AuthStorage();
                    // Используем рефлексию, чтобы записать токен в приватное поле или свойство
                    var field = typeof(AuthStorage).GetField("token", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
                    if (field != null)
                    {
                        field.SetValue(_storage, token);
                        return true;
                    }
                    
                    var prop = typeof(AuthStorage).GetProperty("Token", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (prop != null)
                    {
                        prop.SetValue(_storage, token);
                        return true;
                    }
                }
            }
        }
        catch { }
        return false;
    }

    private void OpenBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true }); }
        catch { StatusText.Text = "Нажми кнопку ниже, чтобы войти"; }
    }

    public void AuthButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_currentAuthUrl)) OpenBrowser(_currentAuthUrl);
    }

    private async Task<bool> WaitForAuthAsync()
    {
        for (int i = 0; i < 60; i++)
        {
            try 
            {
                await _api.User.AuthorizeByQRAsync(_storage);
                if (_storage.IsAuthorized) return true;
            }
            catch { }
            await Task.Delay(2000);
        }
        return false;
    }

    private void LogDetailedError(Exception ex, string context)
    {
        string errorDetails = $"{ex.GetType().Name}: {ex.Message}";
        Console.WriteLine($"\n--- {context} ERROR DETAILED ---");
        
        void DumpObject(object obj, string indent = "") {
            if (obj == null) return;
            var props = obj.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);
            foreach (var p in props) {
                try {
                    var val = p.GetValue(obj);
                    if (val == null) continue;
                    
                    Console.WriteLine($"{indent}Property {p.Name}: {val}");
                    
                    // Если это строка, и она похожа на код ошибки, запоминаем
                    if (val is string s && (p.Name == "Name" || p.Name == "Error" || p.Name == "Message")) {
                        if (s != ex.Message) errorDetails = $"{s}";
                    }

                    // Если это объект из библиотеки Яндекса, заходим внутрь
                    if (val.GetType().FullName.StartsWith("Yandex.Music") && indent.Length < 10) {
                        DumpObject(val, indent + "  ");
                    }
                } catch { }
            }
        }

        DumpObject(ex);
        
        Console.WriteLine("---------------------------------\n");
        StatusText.Text = $"Ошибка {context}: {errorDetails}";
        StatusText.Foreground = Avalonia.Media.Brushes.Red;
        
        // Расширенный список триггеров для переавторизации
        var lowError = errorDetails.ToLower();
        if (lowError.Contains("unauthorized") || lowError.Contains("session") || 
            lowError.Contains("token") || lowError.Contains("401") || lowError.Contains("auth"))
        {
            Console.WriteLine("!!! Обнаружена ошибка авторизации. Сбрасываю токен...");
            if (File.Exists(TokenFile)) File.Delete(TokenFile);
            _storage = new AuthStorage(); // Полный сброс хранилища
            _ = StartAuthProcessAsync();
        }
    }

    private async Task PlayMyWaveAsync()
    {
        try
        {
            StatusText.Text = "Подключаемся к Волне...";
            var dash = await _api.Radio.GetStationsDashboardAsync(_storage);
            var myWave = dash.Result.Stations.FirstOrDefault();

            if (myWave != null)
            {
                var tracksResponse = await _api.Radio.GetStationTracksAsync(_storage, myWave);
                var track = tracksResponse?.Result?.Sequence?.FirstOrDefault()?.Track;

                if (track != null)
                {
                    StatusText.Text = $"СЕЙЧАС ИГРАЕТ:\n{track.Title}";
                    var link = await _api.Track.GetFileLinkAsync(_storage, track);
                    await _player.Play(link);
                }
                else { StatusText.Text = "Яндекс не отдал треки."; }
            }
            else { StatusText.Text = "Волна не найдена."; }
        }
        catch (Exception ex)
        {
            LogDetailedError(ex, "API");
        }
    }
}
