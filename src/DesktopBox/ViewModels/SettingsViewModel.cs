using System;
using CommunityToolkit.Mvvm.ComponentModel;
using DesktopBox.Services;

namespace DesktopBox.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly IStartupService _startup;
    private readonly IThemeService _theme;
    private readonly IPersistenceService _store;
    private readonly ILocalizerService _localizer;
    private readonly MainViewModel? _mainVm;
    private bool _persistedFollowSystemTheme;
    private bool _persistedIsDark;
    private string _persistedLanguage = "auto";
    private bool _persistedAutoStart;
    private bool _isRollingBack;

    public event EventHandler<Exception>? PersistenceFailed;

    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _followSystemTheme;
    [ObservableProperty] private bool _isDark;
    [ObservableProperty] private string _language = "auto";
    [ObservableProperty] private bool _multiBoxOrganize;
    [ObservableProperty] private bool _doubleClickDesktopToggle = true;
    [ObservableProperty] private bool _autoHideAtEdge = true;
    [ObservableProperty] private bool _autoRouteNewFiles = true;
    [ObservableProperty] private bool _realtimeSyncDesktop = true;

    /// <summary>语言下拉选中索引:0=auto(跟随系统), 1=简体中文, 2=English。</summary>
    public int LangIndex
    {
        get => Language switch { "zh-CN" => 1, "en-US" => 2, _ => 0 };
        set => Language = value switch { 1 => "zh-CN", 2 => "en-US", _ => "auto" };
    }

    public SettingsViewModel(IStartupService startup, IThemeService theme, IPersistenceService store, ILocalizerService localizer, MainViewModel? mainVm = null)
    {
        _startup = startup;
        _theme = theme;
        _store = store;
        _localizer = localizer;
        _mainVm = mainVm;

        var cfg = store.Load();
        // Prefer live registry state; config is a durable preference used to re-apply after upgrades/moves.
        _autoStart = startup.IsEnabled() || cfg.Settings.AutoStart;
        _followSystemTheme = cfg.Settings.FollowSystemTheme;
        _isDark = _followSystemTheme ? _theme.IsSystemDark()
            : cfg.Settings.Theme.Equals("Dark", StringComparison.OrdinalIgnoreCase);
        _language = string.IsNullOrEmpty(cfg.Settings.Language) ? "auto" : cfg.Settings.Language;
        _multiBoxOrganize = cfg.Settings.MultiBoxOrganize;
        _doubleClickDesktopToggle = cfg.Settings.DoubleClickDesktopToggle;
        _autoHideAtEdge = cfg.Settings.AutoHideAtEdge;
        _autoRouteNewFiles = cfg.Settings.AutoRouteNewFiles;
        _realtimeSyncDesktop = cfg.Settings.RealtimeSyncDesktop;

        _persistedFollowSystemTheme = _followSystemTheme;
        _persistedIsDark = _isDark;
        _persistedLanguage = _language;
        _persistedAutoStart = _autoStart;
    }

    partial void OnMultiBoxOrganizeChanged(bool value)
    {
        if (_isRollingBack) return;
        try
        {
            var cfg = _store.Load();
            cfg.Settings.MultiBoxOrganize = value;
            _store.Save(cfg);
        }
        catch (Exception ex)
        {
            ReportPersistenceFailure(ex);
        }
    }

    partial void OnDoubleClickDesktopToggleChanged(bool value)
    {
        if (_isRollingBack) return;
        try
        {
            var cfg = _store.Load();
            cfg.Settings.DoubleClickDesktopToggle = value;
            _store.Save(cfg);
        }
        catch (Exception ex)
        {
            ReportPersistenceFailure(ex);
        }
    }

    partial void OnAutoHideAtEdgeChanged(bool value)
    {
        if (_isRollingBack) return;
        try
        {
            var cfg = _store.Load();
            cfg.Settings.AutoHideAtEdge = value;
            foreach (var b in cfg.Boxes)
                b.AutoHideAtEdge = value;
            _store.Save(cfg);
            _mainVm?.SetAllBoxesAutoHide(value, save: false);
        }
        catch (Exception ex)
        {
            ReportPersistenceFailure(ex);
        }
    }

    partial void OnAutoRouteNewFilesChanged(bool value)
    {
        if (_isRollingBack) return;
        try
        {
            var cfg = _store.Load();
            cfg.Settings.AutoRouteNewFiles = value;
            _store.Save(cfg);
        }
        catch (Exception ex)
        {
            ReportPersistenceFailure(ex);
        }
    }

    partial void OnRealtimeSyncDesktopChanged(bool value)
    {
        if (_isRollingBack) return;
        try
        {
            var cfg = _store.Load();
            cfg.Settings.RealtimeSyncDesktop = value;
            _store.Save(cfg);
        }
        catch (Exception ex)
        {
            ReportPersistenceFailure(ex);
        }
    }

    partial void OnAutoStartChanged(bool value)
    {
        if (_isRollingBack) return;
        try
        {
            if (value) _startup.Enable();
            else _startup.Disable();

            var cfg = _store.Load();
            cfg.Settings.AutoStart = value;
            _store.Save(cfg);
            _persistedAutoStart = value;
        }
        catch (Exception ex)
        {
            _isRollingBack = true;
            try { AutoStart = _persistedAutoStart; }
            finally { _isRollingBack = false; }
            ReportPersistenceFailure(ex);
        }
    }

    partial void OnFollowSystemThemeChanged(bool value)
    {
        if (!_isRollingBack) ApplyChanges();
    }

    partial void OnIsDarkChanged(bool value)
    {
        if (!_isRollingBack && !FollowSystemTheme) ApplyChanges();
    }

    partial void OnLanguageChanged(string value)
    {
        if (_isRollingBack) return;
        try
        {
            // Persist before applying so a failed write cannot leave UI and disk disagreeing.
            var cfg = _store.Load();
            cfg.Settings.Language = value;
            _store.Save(cfg);
            _persistedLanguage = value;
            _localizer.Apply(value);
        }
        catch (Exception ex)
        {
            _isRollingBack = true;
            try { Language = _persistedLanguage; }
            finally { _isRollingBack = false; }
            OnPropertyChanged(nameof(LangIndex));
            ReportPersistenceFailure(ex);
        }
    }

    public void ApplyChanges()
    {
        try
        {
            var cfg = _store.Load();
            cfg.Settings.FollowSystemTheme = FollowSystemTheme;
            if (!FollowSystemTheme) cfg.Settings.Theme = IsDark ? "Dark" : "Light";
            _store.Save(cfg);
            _persistedFollowSystemTheme = FollowSystemTheme;
            _persistedIsDark = IsDark;
        }
        catch (Exception ex)
        {
            _isRollingBack = true;
            try
            {
                FollowSystemTheme = _persistedFollowSystemTheme;
                IsDark = _persistedIsDark;
            }
            finally { _isRollingBack = false; }
            ReportPersistenceFailure(ex);
            return;
        }

        if (FollowSystemTheme)
        {
            _theme.ApplySystem();
        }
        else
        {
            _theme.StopFollowingSystem();
            _theme.Apply(IsDark ? "Dark" : "Light");
        }
    }

    private void ReportPersistenceFailure(Exception exception)
    {
        App.LogError(exception, "SettingsViewModel.Save");
        PersistenceFailed?.Invoke(this, exception);
    }
}
