using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DesktopBox.Helpers;
using DesktopBox.Models;
using DesktopBox.Services;
using DesktopBox.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace DesktopBox.Controls;

public partial class DesktopCanvasControl : UserControl
{
    private MainViewModel? MainVm => DataContext as MainViewModel;
    private readonly ILocalizerService _localizer;

    public DesktopCanvasControl()
    {
        InitializeComponent();
        _localizer = App.Services.GetRequiredService<ILocalizerService>();

        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        Drop += OnDrop;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ItemDragDrop.DragSourceItemFormat) ||
            e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (MainVm is null) return;
        var pos = e.GetPosition(this);

        if (e.Data.GetDataPresent(ItemDragDrop.DragSourceItemFormat))
        {
            if (e.Data.GetDataPresent(ItemDragDrop.DragSourceItemListFormat)
                && e.Data.GetData(ItemDragDrop.DragSourceItemListFormat) is Guid[] itemIds && itemIds.Length > 0)
            {
                MainVm.MoveItemsToDesktop(itemIds, pos.X, pos.Y);
            }
            else if (e.Data.GetData(ItemDragDrop.DragSourceItemFormat) is Guid singleId)
            {
                var found = MainVm.FindItemAndContainer(singleId);
                if (found is not null)
                {
                    if (found.Value.Box is null)
                    {
                        MainVm.RepositionDesktopItem(found.Value.Item, pos.X, pos.Y);
                    }
                    else
                    {
                        MainVm.MoveItemToDesktop(found.Value.Item, pos.X, pos.Y);
                    }
                }
            }
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            double curX = pos.X;
            double curY = pos.Y;
            foreach (var path in paths)
            {
                MainVm.AddDesktopItem(path, curX, curY);
                curY += DesktopGridHelper.CellHeight;
            }
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnCanvasMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Grid or Canvas or ItemsControl)
        {
            if (e.ClickCount == 2)
            {
                MainVm?.ToggleDesktopVisibilityCommand.Execute(null);
                e.Handled = true;
                return;
            }
            MainVm?.ClearSelection();
        }
    }

    private void OnCanvasMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Grid or Canvas or ItemsControl)
        {
            ShowDesktopContextMenu();
            e.Handled = true;
        }
    }

    private void ShowDesktopContextMenu()
    {
        if (MainVm is null) return;

        var menu = new ContextMenu();
        var itemNewBox = new MenuItem { Header = _localizer["menu.newBox"] };
        itemNewBox.Click += (_, _) => MainVm.AddBoxCommand.Execute(null);
        menu.Items.Add(itemNewBox);

        var itemOrganize = new MenuItem { Header = _localizer["menu.organize"] };
        itemOrganize.Click += (_, _) => MainVm.OrganizeCommand.Execute(null);
        menu.Items.Add(itemOrganize);

        var itemSys = new MenuItem { Header = _localizer["menu.addSysIcons"] };
        itemSys.Click += (_, _) => MainVm.AddSystemIconsBoxCommand.Execute(null);
        menu.Items.Add(itemSys);

        var itemAlign = new MenuItem { Header = _localizer["canvas.menu.alignGrid"] };
        itemAlign.Click += (_, _) => MainVm.AlignDesktopItemsToGrid();
        menu.Items.Add(itemAlign);

        menu.Items.Add(new Separator());

        var itemSettings = new MenuItem { Header = _localizer["menu.settings"] };
        itemSettings.Click += (_, _) =>
        {
            var win = App.Services.GetRequiredService<Views.SettingsWindow>();
            win.Show();
            win.Activate();
        };
        menu.Items.Add(itemSettings);

        menu.PlacementTarget = this;
        menu.IsOpen = true;
    }
}
