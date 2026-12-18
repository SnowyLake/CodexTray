using CodexTray.Core;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using Wpf.Ui.Animations;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Binding = System.Windows.Data.Binding;
using Controls = System.Windows.Controls;
using Primitives = System.Windows.Controls.Primitives;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Input = System.Windows.Input;

namespace CodexTray.App;

internal sealed partial class TrayPopupWindow : Window
{
    private const int k_GwlExStyle = -20;
    private const int k_WsExToolWindow = 0x00000080;
    private const int k_DwmwaUseImmersiveDarkMode = 20;
    private const int k_DwmwaWindowCornerPreference = 33;
    private const int k_DwmwaSystemBackdropType = 38;
    private const int k_DwmwaMicaEffect = 1029;
    private const int k_DwmwcpRound = 2;
    private const int k_DwmsbtNone = 1;
    private const int k_DwmsbtMainWindow = 2;
    private static readonly DependencyProperty s_DonutRevealProgressProperty = DependencyProperty.RegisterAttached("DonutRevealProgress", typeof(double), typeof(TrayPopupWindow),
                                                                                                                new PropertyMetadata(1d, OnDonutRevealProgressChanged));
    private readonly Dictionary<FrameworkElement, Storyboard> m_Transitions = [];
    private readonly Dictionary<FrameworkElement, Storyboard> m_ChartAnimations = [];
    private readonly HashSet<Controls.ItemsControl> m_EnteredCharts = [];
    private ContentDialog? m_ContentDialog;
    private int m_CurrentPageIndex = -1;
    private bool m_IsClosed;

    /// <summary>
    /// Creates the WPF tray popup window.
    /// </summary>
    public TrayPopupWindow(TrayPopupViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        Loaded += (_, _) => m_CurrentPageIndex = PageViewport.Children.IndexOf(PageViewport.Children.OfType<UIElement>().FirstOrDefault(page => page.IsVisible));
        ApplyThemeMode();
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    /// <summary>
    /// Applies theme and backdrop changes from the retained view model while this window is open.
    /// </summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is TrayPopupViewModel viewModel)
        {
            switch (args.PropertyName)
            {
                case nameof(TrayPopupViewModel.ThemeMode):
                    ApplyThemeMode();
                    ApplyBackdrop();
                    break;
                case nameof(TrayPopupViewModel.MicaEnabled):
                    ApplyBackdrop();
                    break;
                case nameof(TrayPopupViewModel.IsInAppDialogOpen):
                    if (viewModel.IsInAppDialogOpen)
                    {
                        ShowInAppDialog(viewModel);
                    }
                    else
                    {
                        CloseInAppDialog();
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// Releases window subscriptions and dismisses transient dialogs before the view model is reused.
    /// </summary>
    protected override void OnClosed(EventArgs args)
    {
        m_IsClosed = true;
        foreach (FrameworkElement element in m_Transitions.Keys.ToArray())
        {
            ApplyPageTransition(element, Transition.None, 200);
        }
        foreach (FrameworkElement element in m_ChartAnimations.Keys.ToArray())
        {
            ResetChartAnimation(element);
        }
        m_EnteredCharts.Clear();
        CloseChartToolTip();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        CloseInAppDialog();
        if (DataContext is TrayPopupViewModel viewModel)
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.DismissInAppDialog();
        }

        base.OnClosed(args);
    }

    private void ToolTip_Loaded(object sender, RoutedEventArgs args)
    {
        if (sender is Controls.ToolTip toolTip && toolTip.Template.FindName("Border", toolTip) is Controls.Border border)
        {
            // WPF UI hard-codes template padding instead of binding it to ToolTip.Padding.
            border.Padding = new Thickness(8, 2, 8, 2);
        }
    }

    private void Chart_Loaded(object sender, RoutedEventArgs args) => EnterChart((Controls.ItemsControl)sender);

    private void Chart_TargetUpdated(object sender, System.Windows.Data.DataTransferEventArgs args)
    {
        if (!ReferenceEquals(args.TargetObject, sender))
        {
            return;
        }
        Controls.ItemsControl chart = (Controls.ItemsControl)sender;
        if (args.Property == TagProperty)
        {
            m_EnteredCharts.Remove(chart);
            ResetChartAnimation(chart);
        }
        if (args.Property == Controls.ItemsControl.ItemsSourceProperty || args.Property == TagProperty)
        {
            EnterChart(chart);
        }
    }

    private void Chart_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is Controls.ItemsControl chart)
        {
            if (chart.IsVisible)
            {
                EnterChart(chart);
            }
            else
            {
                Chart_Unloaded(chart, new RoutedEventArgs());
            }
        }
    }

    private void Chart_Unloaded(object sender, RoutedEventArgs args)
    {
        Controls.ItemsControl chart = (Controls.ItemsControl)sender;
        m_EnteredCharts.Remove(chart);
        ResetChartAnimation(chart);
    }

    private void EnterChart(Controls.ItemsControl chart)
    {
        // Keep entry state on the container: refreshes replace its items, including their Loaded events.
        bool hasData = chart.Items.OfType<TokenCostDonutSegment>().Any() || chart.Items.OfType<TokenCostChartDay>().Any(day => day.BarHeight > 0);
        if (!m_IsClosed && chart.IsLoaded && chart.IsVisible && hasData && m_EnteredCharts.Add(chart))
        {
            AnimateChart(chart, 1, 1, entrance: true);
        }
    }

    private void ChartItem_MouseEnter(object sender, Input.MouseEventArgs args)
    {
        Controls.Grid item = (Controls.Grid)sender;
        Controls.ToolTip toolTip = (Controls.ToolTip)Resources["ChartToolTip"];
        if (toolTip.PlacementTarget is Controls.Grid previous && !ReferenceEquals(previous, item))
        {
            AnimateChart((FrameworkElement)previous.Children[0], 1, 1);
        }
        // WPF's tooltip safe area spans overlapping segment bounds and can retain the previous owner's text.
        toolTip.IsOpen = false;
        toolTip.PlacementTarget = item;
        toolTip.Content = item.ToolTip;
        toolTip.IsOpen = true;
        FrameworkElement visual = (FrameworkElement)item.Children[0];
        AnimateChart(visual, visual is Controls.Border ? 1.12 : 1.04, 1.04);
    }

    private void ChartItem_MouseLeave(object sender, Input.MouseEventArgs args)
    {
        Controls.Grid item = (Controls.Grid)sender;
        CloseChartToolTip(item);
        AnimateChart((FrameworkElement)item.Children[0], 1, 1);
    }

    private void CloseChartToolTip(Controls.Grid? item = null)
    {
        Controls.ToolTip toolTip = (Controls.ToolTip)Resources["ChartToolTip"];
        if (item == null || ReferenceEquals(toolTip.PlacementTarget, item))
        {
            toolTip.IsOpen = false;
            toolTip.PlacementTarget = null;
            toolTip.Content = null;
        }
    }

    private void ChartItem_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is Controls.Grid { IsVisible: false } item)
        {
            CloseChartToolTip(item);
            ResetChartAnimation((FrameworkElement)item.Children[0]);
        }
    }

    private void ChartItem_Unloaded(object sender, RoutedEventArgs args)
    {
        Controls.Grid item = (Controls.Grid)sender;
        CloseChartToolTip(item);
        ResetChartAnimation((FrameworkElement)item.Children[0]);
    }

    private void ResetChartAnimation(FrameworkElement element)
    {
        if (m_ChartAnimations.Remove(element, out Storyboard? animation))
        {
            animation.Remove(element);
        }
        if (element.RenderTransform is ScaleTransform { IsFrozen: false } scale)
        {
            scale.ScaleX = 1;
            scale.ScaleY = 1;
        }
    }

    private void AnimateChart(FrameworkElement element, double targetX, double targetY, bool entrance = false)
    {
        ScaleTransform scale = (ScaleTransform)element.RenderTransform;
        if (scale.IsFrozen)
        {
            scale = scale.Clone();
            element.RenderTransform = scale;
        }
        double fromX = scale.ScaleX;
        double fromY = entrance && element.Name == "TokenCostChartItemsControl" ? 0 : scale.ScaleY;
        ResetChartAnimation(element);
        scale.ScaleX = targetX;
        scale.ScaleY = targetY;
        if (m_IsClosed || !element.IsVisible || !SystemParameters.ClientAreaAnimation
            || !Wpf.Ui.Hardware.HardwareAcceleration.IsSupported(Wpf.Ui.Hardware.RenderingTier.PartialAcceleration))
        {
            return;
        }

        TimeSpan duration = TimeSpan.FromMilliseconds(entrance ? 220 : 120);
        Storyboard animation = new() { FillBehavior = FillBehavior.Stop };
        foreach ((DependencyProperty property, double from, double to) in new[] { (ScaleTransform.ScaleXProperty, fromX, targetX), (ScaleTransform.ScaleYProperty, fromY, targetY) })
        {
            if (from != to)
            {
                DoubleAnimation resize = new(from, to, duration) { DecelerationRatio = 0.7 };
                Storyboard.SetTarget(resize, element);
                Storyboard.SetTargetProperty(resize, new PropertyPath("(0).(1)", RenderTransformProperty, property));
                animation.Children.Add(resize);
            }
        }
        if (entrance)
        {
            DoubleAnimation fade = new(0, 1, duration) { DecelerationRatio = 0.7 };
            Storyboard.SetTarget(fade, element);
            Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
            animation.Children.Add(fade);
            if (element.Name == "TokenCostDonutItemsControl")
            {
                DoubleAnimation reveal = new(0, 1, duration) { DecelerationRatio = 0.7 };
                Storyboard.SetTarget(reveal, element);
                Storyboard.SetTargetProperty(reveal, new PropertyPath(s_DonutRevealProgressProperty));
                animation.Children.Add(reveal);
            }
        }
        if (animation.Children.Count == 0)
        {
            return;
        }
        m_ChartAnimations[element] = animation;
        animation.Completed += (_, _) =>
        {
            if (m_ChartAnimations.TryGetValue(element, out Storyboard? current) && ReferenceEquals(current, animation))
            {
                m_ChartAnimations.Remove(element);
                animation.Remove(element);
            }
        };
        animation.Begin(element, HandoffBehavior.SnapshotAndReplace, true);
    }

    private static void OnDonutRevealProgressChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        Controls.ItemsControl chart = (Controls.ItemsControl)sender;
        double progress = (double)args.NewValue;
        if (progress >= 1)
        {
            chart.Clip = null;
            return;
        }
        if (progress <= 0)
        {
            chart.Clip = Geometry.Empty;
            return;
        }

        const double center = 72;
        const double radius = 104;
        StreamGeometry clip = new();
        using (StreamGeometryContext context = clip.Open())
        {
            foreach (TokenCostDonutSegment segment in chart.Items)
            {
                double start = (segment.StartAngle + segment.SweepAngle) * Math.PI / 180;
                double sweep = segment.SweepAngle * progress;
                double end = start - sweep * Math.PI / 180;
                context.BeginFigure(new System.Windows.Point(center, center), isFilled: true, isClosed: true);
                context.LineTo(new System.Windows.Point(center + radius * Math.Cos(start), center + radius * Math.Sin(start)), isStroked: false, isSmoothJoin: false);
                context.ArcTo(new System.Windows.Point(center + radius * Math.Cos(end), center + radius * Math.Sin(end)), new System.Windows.Size(radius, radius), 0,
                              sweep > 180, SweepDirection.Counterclockwise, isStroked: false, isSmoothJoin: false);
            }
        }
        clip.Freeze();
        chart.Clip = clip;
    }

    private void Page_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        ApplyPageTransition(sender, Transition.FadeIn, 160);
    }

    private void TransitionElement_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is UIElement { IsVisible: false })
        {
            ApplyPageTransition(sender, Transition.None, 200);
        }
    }

    private void SessionRegion_TargetUpdated(object sender, System.Windows.Data.DataTransferEventArgs args)
    {
        if (args.Property != VisibilityProperty || !ReferenceEquals(args.TargetObject, sender))
        {
            return;
        }
        double offset = sender is Controls.ContentControl { Content: SessionLogListViewModel } ? 30 : -30;
        ApplyPageTransition(sender, IsLoaded && !HasTransitioningAncestor((DependencyObject)sender) ? Transition.FadeIn : Transition.None, 200, offset);
    }

    private bool HasTransitioningAncestor(DependencyObject element) => m_Transitions.Keys.Any(parent => parent != element && parent.IsAncestorOf(element));

    private void QuotaContent_Loaded(object sender, RoutedEventArgs args)
    {
        FrameworkElement content = (FrameworkElement)sender;
        if (content.DataContext is not TrayPopupViewModel.QuotaPagerViewModel pager)
        {
            return;
        }

        pager.PageTurned += OnPageTurned;
        content.Unloaded += OnUnloaded;

        void OnPageTurned(int direction)
        {
            Transition slide = direction > 0 ? Transition.SlideRight : Transition.SlideLeft;
            ApplyPageTransition(content, HasTransitioningAncestor(content) ? Transition.None : slide, 200);
        }

        void OnUnloaded(object sender, RoutedEventArgs args)
        {
            pager.PageTurned -= OnPageTurned;
            content.Unloaded -= OnUnloaded;
            ApplyPageTransition(content, Transition.None, 200);
        }
    }

    private void MainPage_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (!IsLoaded)
        {
            ApplyPageTransition(sender, Transition.None, 200);
            return;
        }
        if (sender is UIElement element)
        {
            int pageIndex = PageViewport.Children.IndexOf(element);
            Transition transition = pageIndex == m_CurrentPageIndex ? Transition.None : pageIndex > m_CurrentPageIndex ? Transition.SlideRight : Transition.SlideLeft;
            if (element.IsVisible)
            {
                m_CurrentPageIndex = pageIndex;
            }
            ApplyPageTransition(element, transition, 200);
        }
    }

    private void ApplyPageTransition(object sender, Transition transition, int duration, double verticalOffset = 0)
    {
        if (sender is FrameworkElement element)
        {
            if (m_Transitions.Remove(element, out Storyboard? previous))
            {
                previous.Remove(element);
            }
            element.BeginAnimation(OpacityProperty, null);
            if (element.RenderTransform is TranslateTransform transform)
            {
                transform.BeginAnimation(TranslateTransform.XProperty, null);
                transform.BeginAnimation(TranslateTransform.YProperty, null);
            }
            if (transition != Transition.None && element.IsVisible && SystemParameters.ClientAreaAnimation
                && Wpf.Ui.Hardware.HardwareAcceleration.IsSupported(Wpf.Ui.Hardware.RenderingTier.PartialAcceleration))
            {
                Storyboard animation = new() { FillBehavior = FillBehavior.Stop };
                DoubleAnimation fade = new(0, 1, TimeSpan.FromMilliseconds(duration)) { DecelerationRatio = 0.7 };
                Storyboard.SetTarget(fade, element);
                Storyboard.SetTargetProperty(fade, new PropertyPath(OpacityProperty));
                animation.Children.Add(fade);
                double horizontalOffset = transition == Transition.SlideRight ? 50 : transition == Transition.SlideLeft ? -50 : 0;
                if (horizontalOffset != 0 || verticalOffset != 0)
                {
                    TranslateTransform slide = new();
                    element.SetCurrentValue(RenderTransformProperty, slide);
                    DoubleAnimation move = new(horizontalOffset != 0 ? horizontalOffset : verticalOffset, 0, TimeSpan.FromMilliseconds(duration)) { DecelerationRatio = 0.7 };
                    Storyboard.SetTarget(move, element);
                    Storyboard.SetTargetProperty(move, new PropertyPath("(0).(1)", RenderTransformProperty, horizontalOffset != 0 ? TranslateTransform.XProperty : TranslateTransform.YProperty));
                    animation.Children.Add(move);
                }
                m_Transitions[element] = animation;
                animation.Completed += (_, _) =>
                {
                    // A queued completion must not remove a replacement transition.
                    if (m_Transitions.TryGetValue(element, out Storyboard? current) && ReferenceEquals(current, animation))
                    {
                        m_Transitions.Remove(element);
                        animation.Remove(element);
                    }
                };
                animation.Begin(element, HandoffBehavior.SnapshotAndReplace, true);
            }
        }
    }

    private async void ShowInAppDialog(TrayPopupViewModel viewModel)
    {
        ContentDialog dialog = new(DialogHost)
        {
            DataContext = viewModel,
            DialogMaxWidth = 300,
            DialogMaxHeight = 460,
            DialogMargin = new Thickness(24),
            Padding = new Thickness(20),
            Style = (Style)FindResource("InAppDialogStyle"),
        };
        dialog.SetBinding(ContentDialog.TitleProperty, new Binding(nameof(TrayPopupViewModel.InAppDialogTitle)));
        Controls.TextBlock message = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        message.SetBinding(Controls.TextBlock.TextProperty, new Binding(nameof(TrayPopupViewModel.InAppDialogMessage)));
        dialog.Content = message;
        dialog.Loaded += (_, _) =>
        {
            if (dialog.Template.FindName("DialogRootGrid", dialog) is Controls.Grid root)
            {
                // The library shadow rasterizes the entire dialog, including its text.
                foreach (Controls.Border surface in root.Children.OfType<Controls.Border>())
                {
                    surface.Effect = null;
                }
            }
            Page_IsVisibleChanged(dialog, default);
        };
        // Resolve the action on the click, before an asynchronous close can race a replacement request.
        dialog.ButtonClicked += (_, args) =>
        {
            if (!ReferenceEquals(m_ContentDialog, dialog) || !viewModel.IsInAppDialogOpen)
            {
                return;
            }

            CloseInAppDialog();
            if (args.Button == ContentDialogButton.Primary || !viewModel.HasInAppDialogSecondaryButton)
            {
                viewModel.ConfirmInAppDialogCommand.Execute(null);
            }
            else
            {
                viewModel.DismissInAppDialog();
            }
        };
        m_ContentDialog = dialog;
        await dialog.ShowAsync();
        if (ReferenceEquals(m_ContentDialog, dialog))
        {
            m_ContentDialog = null;
            viewModel.DismissInAppDialog();
        }
    }

    private void CloseInAppDialog()
    {
        ContentDialog? dialog = m_ContentDialog;
        m_ContentDialog = null;
        if (dialog != null)
        {
            ApplyPageTransition(dialog, Transition.None, 160);
        }
        dialog?.Hide();
        DialogHost.Content = null;
    }

    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs args)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!m_IsClosed && DataContext is TrayPopupViewModel viewModel)
            {
                ApplyThemeMode();
                ApplyBackdrop();
            }
        });
    }

    /// <summary>
    /// Shows the popup near a visible tray icon or at the work area corner.
    /// </summary>
    public void ShowNearTray(Drawing.Point? trayIconPosition)
    {
        WindowState = WindowState.Normal;
        new WindowInteropHelper(this).EnsureHandle();
        PositionNearTray(trayIconPosition);

        if (!IsVisible)
        {
            Show();
        }

        Activate();
        ForceForeground();
        ApplyBackdrop();
    }

    /// <summary>
    /// Forces the popup to the foreground so it can receive keyboard input.
    /// </summary>
    private void ForceForeground()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle == 0)
        {
            return;
        }

        nint foregroundWindow = GetForegroundWindow();
        uint foregroundThread = GetWindowThreadProcessId(foregroundWindow, out _);
        uint currentThread = GetCurrentThreadId();
        if (foregroundThread != currentThread && foregroundThread != 0)
        {
            AttachThreadInput(currentThread, foregroundThread, true);
            SetForegroundWindow(handle);
            AttachThreadInput(currentThread, foregroundThread, false);
        }
        else
        {
            SetForegroundWindow(handle);
        }

        Activate();
        Focus();
    }

    /// <summary>
    /// Applies window interop attributes after the handle is created.
    /// </summary>
    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        HideFromAltTab();
        TryApplyRoundedCorners();
        ApplyBackdrop();
    }

    /// <summary>
    /// Timestamp of the last hide triggered by losing focus, used to debounce tray icon clicks.
    /// </summary>
    public DateTime LastDeactivatedHideUtc { get; private set; }

    /// <summary>
    /// Hides the popup when it loses focus.
    /// </summary>
    protected override void OnDeactivated(EventArgs args)
    {
        base.OnDeactivated(args);
        if (DataContext is TrayPopupViewModel { IsPanelPinned: true } or TrayPopupViewModel { IsModalOpen: true } || HasOpenComboBox(this) || HasOpenContextMenu(this))
        {
            return;
        }

        LastDeactivatedHideUtc = DateTime.UtcNow;
        Hide();
    }

    /// <summary>
    /// Handles keyboard shortcuts for the popup.
    /// </summary>
    protected override void OnKeyDown(Input.KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (args.Key == Input.Key.Escape && DataContext is TrayPopupViewModel { IsInAppDialogOpen: true } viewModel)
        {
            viewModel.DismissInAppDialog();
            args.Handled = true;
            return;
        }

        if (args.Key == Input.Key.Escape)
        {
            Hide();
            args.Handled = true;
        }
    }

    protected override void OnPreviewKeyDown(Input.KeyEventArgs args)
    {
        base.OnPreviewKeyDown(args);
        // The library's single Close button also serves as OK; Esc must always cancel pending actions.
        if (args.Key == Input.Key.Escape && DataContext is TrayPopupViewModel { IsInAppDialogOpen: true } viewModel)
        {
            viewModel.DismissInAppDialog();
            args.Handled = true;
        }
    }

    /// <summary>
    /// Opens a settings selection menu below its button.
    /// </summary>
    private void OpenSelectionMenu(object sender, RoutedEventArgs args)
    {
        if (sender is Controls.Button { ContextMenu: { } contextMenu } button)
        {
            contextMenu.PlacementTarget = button;
            contextMenu.IsOpen = true;
            args.Handled = true;
        }
    }

    /// <summary>
    /// Keeps the external session-log bar in sync without taking width away from the columns.
    /// </summary>
    private void SessionLogList_ScrollChanged(object sender, Controls.ScrollChangedEventArgs args)
    {
        if (sender is not Controls.ScrollViewer viewer || FindSessionLogBar(viewer) is not Primitives.ScrollBar bar)
        {
            return;
        }

        bar.Maximum = Math.Max(0, viewer.ScrollableHeight);
        bar.ViewportSize = Math.Max(0, viewer.ViewportHeight);
        bar.LargeChange = Math.Max(1, viewer.ViewportHeight);
        bar.Visibility = viewer.ScrollableHeight > 0 ? Visibility.Visible : Visibility.Hidden;
        if (Math.Abs(bar.Value - viewer.VerticalOffset) > 0.5)
        {
            bar.Value = viewer.VerticalOffset;
        }
    }

    /// <summary>
    /// Scrolls the session-log list from its external bar.
    /// </summary>
    private void SessionLogBar_Scroll(object sender, Primitives.ScrollEventArgs args)
    {
        if (sender is not DependencyObject source || FindSessionLogScroller(source) is not Controls.ScrollViewer viewer)
        {
            return;
        }

        if (Math.Abs(viewer.VerticalOffset - args.NewValue) > 0.5)
        {
            viewer.ScrollToVerticalOffset(args.NewValue);
        }
    }

    /// <summary>
    /// At the list edge, the wheel moves between session-log pages.
    /// </summary>
    private void SessionLogList_PreviewMouseWheel(object sender, Input.MouseWheelEventArgs args)
    {
        if (sender is not Controls.ScrollViewer viewer || viewer.DataContext is not SessionLogListViewModel logs || args.Delta == 0)
        {
            return;
        }

        bool atBottom = viewer.ScrollableHeight <= 1 || viewer.VerticalOffset >= viewer.ScrollableHeight - 1;
        bool atTop = viewer.VerticalOffset <= 1;
        if (args.Delta < 0 && atBottom && logs.CanGoNext)
        {
            logs.NextPage();
            viewer.ScrollToVerticalOffset(0);
            args.Handled = true;
            return;
        }

        if (args.Delta > 0 && atTop && logs.CanGoPrevious)
        {
            logs.PreviousPage();
            viewer.ScrollToVerticalOffset(0);
            args.Handled = true;
        }
    }

    /// <summary>
    /// Shows the full model name tooltip only when the session-log cell is truncated.
    /// </summary>
    private void SessionLogModel_ToolTipOpening(object sender, Controls.ToolTipEventArgs args)
    {
        if (sender is not Controls.TextBlock textBlock || !IsTextTrimmed(textBlock))
        {
            args.Handled = true;
        }
    }

    internal static bool IsTextTrimmed(Controls.TextBlock textBlock)
    {
        if (string.IsNullOrEmpty(textBlock.Text) || textBlock.ActualWidth <= 0)
        {
            return false;
        }

        double availableWidth = textBlock.ActualWidth - textBlock.Padding.Left - textBlock.Padding.Right;
        if (availableWidth <= 0)
        {
            return false;
        }

        Typeface typeface = new(textBlock.FontFamily, textBlock.FontStyle, textBlock.FontWeight, textBlock.FontStretch);
        FormattedText formattedText = new(
            textBlock.Text,
            CultureInfo.CurrentCulture,
            textBlock.FlowDirection,
            typeface,
            textBlock.FontSize,
            textBlock.Foreground,
            null,
            TextOptions.GetTextFormattingMode(textBlock),
            VisualTreeHelper.GetDpi(textBlock).PixelsPerDip);
        return formattedText.Width > availableWidth + 0.1;
    }

    /// <summary>
    /// Returns the session-log list to the top after a pager click.
    /// </summary>
    private void SessionLogPager_Click(object sender, RoutedEventArgs args)
    {
        if (sender is DependencyObject source && FindSessionLogScroller(source) is Controls.ScrollViewer viewer)
        {
            viewer.ScrollToVerticalOffset(0);
        }
    }

    /// <summary>
    /// Finds the external bar that shares a parent with the session-log scroller.
    /// </summary>
    private static Primitives.ScrollBar? FindSessionLogBar(Controls.ScrollViewer viewer)
    {
        if (VisualTreeHelper.GetParent(viewer) is not DependencyObject parent)
        {
            return null;
        }

        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < count; index++)
        {
            if (VisualTreeHelper.GetChild(parent, index) is Primitives.ScrollBar bar)
            {
                return bar;
            }
        }

        return null;
    }

    /// <summary>
    /// Finds the session-log scroller under the nearest parent that contains one.
    /// </summary>
    private static Controls.ScrollViewer? FindSessionLogScroller(DependencyObject source)
    {
        DependencyObject? current = VisualTreeHelper.GetParent(source);
        while (current != null)
        {
            Controls.ScrollViewer? viewer = FindDescendantScrollViewer(current);
            if (viewer != null)
            {
                return viewer;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    /// <summary>
    /// Returns the first scroll viewer under a session-log root.
    /// </summary>
    private static Controls.ScrollViewer? FindDescendantScrollViewer(DependencyObject source)
    {
        int count = VisualTreeHelper.GetChildrenCount(source);
        for (int index = 0; index < count; index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(source, index);
            if (child is Controls.ScrollViewer viewer)
            {
                return viewer;
            }

            Controls.ScrollViewer? nested = FindDescendantScrollViewer(child);
            if (nested != null)
            {
                return nested;
            }
        }

        return null;
    }

    /// <summary>
    /// Switches a multi-page quota card with the mouse wheel.
    /// </summary>
    private void QuotaCard_PreviewMouseWheel(object sender, Input.MouseWheelEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: TrayPopupViewModel.QuotaPagerViewModel pager } && pager.HasMultiplePages && args.Delta != 0)
        {
            if (DataContext is TrayPopupViewModel viewModel && ReferenceEquals(pager, viewModel.CodexQuotaPager))
            {
                pager.SelectQuota(args.Delta < 0 ? pager.SecondQuota : pager.FirstQuota);
            }
            else
            {
                pager.SelectAdjacent(args.Delta < 0 ? 1 : -1);
            }
            args.Handled = true;
        }
    }

    /// <summary>
    /// Positions the popup near a visible tray icon or at the work area corner.
    /// </summary>
    private void PositionNearTray(Drawing.Point? trayIconPosition)
    {
        Forms.Screen screen = Forms.Screen.FromPoint(trayIconPosition ?? Forms.Control.MousePosition);
        double scaleX = 1.0;
        double scaleY = 1.0;
        HwndSource? source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (source?.CompositionTarget != null)
        {
            Matrix transform = source.CompositionTarget.TransformFromDevice;
            scaleX = transform.M11;
            scaleY = transform.M22;
        }

        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : Height;
        Rect workArea = new(
            screen.WorkingArea.Left * scaleX,
            screen.WorkingArea.Top * scaleY,
            screen.WorkingArea.Width * scaleX,
            screen.WorkingArea.Height * scaleY);

        Left = workArea.Right - width - 10;
        Top = workArea.Bottom - height - 10;

        if (trayIconPosition is not { } iconPosition
            || !screen.Bounds.Contains(iconPosition)
            || screen.WorkingArea.Contains(iconPosition))
        {
            return;
        }

        double minimumLeft = workArea.Left + 10;
        double maximumLeft = Math.Max(minimumLeft, workArea.Right - width - 10);
        double minimumTop = workArea.Top + 10;
        double maximumTop = Math.Max(minimumTop, workArea.Bottom - height - 10);
        double centeredLeft = Math.Clamp(iconPosition.X * scaleX - width / 2, minimumLeft, maximumLeft);
        double centeredTop = Math.Clamp(iconPosition.Y * scaleY - height / 2, minimumTop, maximumTop);

        if (iconPosition.Y < screen.WorkingArea.Top)
        {
            Left = centeredLeft;
            Top = minimumTop;
        }
        else if (iconPosition.Y >= screen.WorkingArea.Bottom)
        {
            Left = centeredLeft;
            Top = maximumTop;
        }
        else if (iconPosition.X < screen.WorkingArea.Left)
        {
            Left = minimumLeft;
            Top = centeredTop;
        }
        else
        {
            Left = maximumLeft;
            Top = centeredTop;
        }
    }

    /// <summary>
    /// Returns true when a combo box in the popup is currently open.
    /// </summary>
    private static bool HasOpenComboBox(DependencyObject parent)
    {
        if (parent is Controls.ComboBox { IsDropDownOpen: true })
        {
            return true;
        }

        int childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < childCount; index++)
        {
            if (HasOpenComboBox(VisualTreeHelper.GetChild(parent, index)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true when a context menu in the popup is currently open.
    /// </summary>
    private static bool HasOpenContextMenu(DependencyObject parent)
    {
        if (parent is FrameworkElement { ContextMenu.IsOpen: true })
        {
            return true;
        }

        int childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (int index = 0; index < childCount; index++)
        {
            if (HasOpenContextMenu(VisualTreeHelper.GetChild(parent, index)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Hides the popup from the Alt Tab switcher.
    /// </summary>
    private void HideFromAltTab()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        int extendedStyle = GetWindowLong(handle, k_GwlExStyle);
        SetWindowLong(handle, k_GwlExStyle, extendedStyle | k_WsExToolWindow);
    }

    /// <summary>
    /// Applies Windows 11 DWM rounded corners when available.
    /// </summary>
    private void TryApplyRoundedCorners()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        _ = TrySetDwmWindowAttribute(handle, k_DwmwaWindowCornerPreference, k_DwmwcpRound);
    }

    /// <summary>
    /// Applies the selected Windows backdrop or a solid fallback.
    /// </summary>
    private void ApplyBackdrop()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle == 0)
        {
            return;
        }

        bool micaSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        if (micaSupported)
        {
            DisableMica(handle);
        }

        bool applied = micaSupported && !SystemParameters.HighContrast && DataContext is TrayPopupViewModel { MicaEnabled: true } && TryEnableMica(handle);
        if (!applied)
        {
            WindowChrome.SetWindowChrome(this, null);
            SetResourceReference(BackgroundProperty, "ApplicationBackgroundBrush");
            RootBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "ApplicationBackgroundBrush");
            return;
        }

        // Without the former WPF Fluent theme, we must expose the DWM backdrop through the composition surface.
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(0),
            GlassFrameThickness = new Thickness(-1),
            UseAeroCaptionButtons = false,
        });
        WindowBackdrop.RemoveBackground(this);
        RootBorder.Background = System.Windows.Media.Brushes.Transparent;
    }

    /// <summary>
    /// Removes the Mica effect before applying the current setting.
    /// </summary>
    private static void DisableMica(nint handle)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            _ = TrySetDwmWindowAttribute(handle, k_DwmwaSystemBackdropType, k_DwmsbtNone);
            return;
        }

        _ = TrySetDwmWindowAttribute(handle, k_DwmwaMicaEffect, 0);
    }

    /// <summary>
    /// Enables the native Mica backdrop supported by the current Windows 11 build.
    /// </summary>
    private bool TryEnableMica(nint handle)
    {
        _ = TrySetDwmWindowAttribute(handle, k_DwmwaUseImmersiveDarkMode, IsEffectiveDarkTheme() ? 1 : 0);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
        {
            return TrySetDwmWindowAttribute(handle, k_DwmwaSystemBackdropType, k_DwmsbtMainWindow);
        }

        // Windows 11 21H2 predates the public system backdrop attribute.
        return TrySetDwmWindowAttribute(handle, k_DwmwaMicaEffect, 1);
    }

    /// <summary>
    /// Returns whether the effective application theme is dark.
    /// </summary>
    private bool IsEffectiveDarkTheme()
    {
        string? themeMode = (DataContext as TrayPopupViewModel)?.ThemeMode;
        return themeMode == AppSettings.ThemeModeDark
            || (themeMode == AppSettings.ThemeModeSystem && !IsSystemLightTheme());
    }

    /// <summary>
    /// Reads the system application theme preference.
    /// </summary>
    private static bool IsSystemLightTheme()
    {
        try
        {
            object? value = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1);
            return value is int flag && flag != 0;
        }
        catch (Exception exception) when (exception is IOException or System.Security.SecurityException)
        {
            return true;
        }
    }

    /// <summary>
    /// Sets one DWM window attribute and reports whether the platform accepted it.
    /// </summary>
    private static bool TrySetDwmWindowAttribute(nint handle, int attribute, int value)
    {
        try
        {
            return DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int)) >= 0;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Applies the selected WPF UI theme without enabling the separate WPF Fluent theme manager.
    /// </summary>
    private void ApplyThemeMode()
    {
        ThemesDictionary theme = Resources.MergedDictionaries.OfType<ThemesDictionary>().Single();
        ApplicationTheme effectiveTheme = IsEffectiveDarkTheme() ? ApplicationTheme.Dark : ApplicationTheme.Light;
        if (SystemParameters.HighContrast)
        {
            SystemThemeManager.UpdateSystemThemeCache();
            string themeName = ApplicationThemeManager.GetSystemTheme() switch
            {
                SystemTheme.HC1 => "HC1",
                SystemTheme.HC2 => "HC2",
                SystemTheme.HCBlack => "HCBlack",
                _ => "HCWhite",
            };
            theme.Source = new Uri($"pack://application:,,,/Wpf.Ui;component/Resources/Theme/{themeName}.xaml", UriKind.Absolute);
        }
        else
        {
            theme.Theme = effectiveTheme;
        }

        if (System.Windows.Application.Current != null)
        {
            ApplicationAccentColorManager.Apply(ApplicationAccentColorManager.GetColorizationColor(), effectiveTheme, systemAccentColor: true);
            // Window-scoped dictionaries would otherwise shadow the library's application accent resources.
            foreach (System.Collections.DictionaryEntry resource in Wpf.Ui.UiApplication.Current.Resources)
            {
                Resources[resource.Key] = resource.Value;
            }
        }
    }

    /// <summary>
    /// Reads a Win32 window style value.
    /// </summary>
    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    /// <summary>
    /// Writes a Win32 window style value.
    /// </summary>
    [DllImport("user32.dll")]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

    /// <summary>
    /// Sets a DWM window attribute.
    /// </summary>
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    /// <summary>
    /// Brings a window to the foreground.
    /// </summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    /// <summary>
    /// Gets the current foreground window handle.
    /// </summary>
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    /// <summary>
    /// Gets the thread that owns a window.
    /// </summary>
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    /// <summary>
    /// Attaches or detaches the input processing of two threads.
    /// </summary>
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint attachTo, uint attachFrom, [MarshalAs(UnmanagedType.Bool)] bool attach);

    /// <summary>
    /// Gets the current thread identifier.
    /// </summary>
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

}
