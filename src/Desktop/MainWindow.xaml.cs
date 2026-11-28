using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HarnessBridge.Desktop;

public partial class MainWindow : Window
{
    private readonly Pair pair;
    private readonly ObservableCollection<BridgeMessage> messages = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Endpoint? endpoint;
    private string? replyTo;
    private bool busy, closing, mayClose;

    public MainWindow(Pair pair)
    {
        this.pair = pair;
        InitializeComponent();
        string side = Label(pair.Side);
        Title = $"Bifrost · {side}" + (pair.Session == "default" ? "" : $" · {pair.Session}");
        RoleTitle.Text = side;
        RouteText.Text = $"发往 {Label(pair.Peer)}  ·  {pair.LocalUrl.Authority}";
        ConnectionText.Text = "准备连接";
        if (pair.Side == "antigravity") Resources["Accent"] = new SolidColorBrush(Color.FromRgb(89, 72, 158));
        var area = SystemParameters.WorkArea;
        Width = Math.Min(550, Math.Max(MinWidth, area.Width / 2 - 14));
        Height = Math.Min(700, Math.Max(MinHeight, area.Height - 22));
        Left = pair.Side == "codex" ? area.Left + Math.Max(4, area.Width / 2 - Width - 5) : area.Left + area.Width / 2 + 5;
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
        Messages.ItemsSource = messages;
        Loaded += OnLoaded;
        Closing += OnClosing;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && SendButton.IsEnabled)
            { e.Handled = true; SendButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        };
        Buttons();
    }

    public Task Ready => ready.Task;
    private static string Label(string side) => side == "codex" ? "Codex" : "Antigravity";

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try
        {
            endpoint = await Task.Run(() => Endpoint.OpenAsync(pair, lifetime.Token));
            endpoint.Changed += QueueUpdate;
            LoadHistory(await Task.Run(endpoint.Store.History));
            ConnectionText.Text = "本端已就绪";
            StatusText.Text = "可以发送或查收消息";
            Buttons();
            ready.TrySetResult();
            var notice = await endpoint.ProbeAsync(lifetime.Token);
            if (!busy && !closing) ConnectionText.Text = notice is null ? "两端已连接" : "本端已就绪";
        }
        catch (Exception ex)
        {
            ready.TrySetException(ex);
            if (!closing) StatusText.Text = "连接失败：" + ex.GetBaseException().Message;
        }
    }

    private void QueueUpdate(BridgeMessage row)
    {
        if (!Dispatcher.HasShutdownStarted && !closing)
            Dispatcher.InvokeAsync(() => Upsert(row));
    }

    private void Upsert(BridgeMessage row)
    {
        var prior = messages.FirstOrDefault(m => m.Incoming == row.Incoming && m.MessageId == row.MessageId);
        if (prior is null) messages.Insert(0, row);
        else
        {
            bool selected = ReferenceEquals(Messages.SelectedItem, prior);
            messages[messages.IndexOf(prior)] = row;
            if (selected) Messages.SelectedItem = row;
        }
    }

    private void LoadHistory(IEnumerable<BridgeMessage> rows)
    {
        var selected = Messages.SelectedItem as BridgeMessage;
        messages.Clear();
        foreach (var row in rows) messages.Add(row);
        if (selected is not null) Messages.SelectedItem = messages.FirstOrDefault(m => m.Incoming == selected.Incoming && m.MessageId == selected.MessageId);
    }

    private void OnSelection(object sender, SelectionChangedEventArgs e)
    {
        if (DetailPanel is null) return;
        var row = Messages.SelectedItem as BridgeMessage;
        DetailPanel.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        DetailBody.Text = row is null ? "" : row.Reply is null ? row.Body : row.Body + "\n\n回复\n" + row.Reply;
        ReplyButton.Visibility = row is { Incoming: true, Reply: null } ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = row is { Incoming: false, TaskId: null } ? Visibility.Visible : Visibility.Collapsed;
        Buttons();
    }

    private void OnChooseReply(object sender, RoutedEventArgs e)
    {
        if (Messages.SelectedItem is not BridgeMessage { Incoming: true, Reply: null } selected) return;
        replyTo = selected.TaskId;
        ComposeLabel.Text = "回复 · " + selected.Preview[..Math.Min(24, selected.Preview.Length)];
        CancelReplyButton.Visibility = Visibility.Visible;
        SendButton.Content = "发送回复";
        Draft.Focus();
    }

    private void OnCancelReply(object sender, RoutedEventArgs e) => ResetMode();

    private void ResetMode()
    {
        replyTo = null;
        ComposeLabel.Text = "写消息";
        CancelReplyButton.Visibility = Visibility.Collapsed;
        SendButton.Content = "发送";
    }

    private void OnDraft(object sender, TextChangedEventArgs e) => Buttons();
    private void Buttons()
    {
        if (SendButton is null) return;
        bool enabled = endpoint is not null && !busy && !closing;
        SendButton.IsEnabled = enabled && !string.IsNullOrWhiteSpace(Draft.Text);
        InboxButton.IsEnabled = enabled;
        ReplyButton.IsEnabled = RetryButton.IsEnabled = CancelReplyButton.IsEnabled = enabled;
        Draft.IsReadOnly = busy;
    }

    private async Task RunAsync(Func<Endpoint,Task> action)
    {
        if (busy || closing || endpoint is null) return;
        busy = true;
        Buttons();
        try { await action(endpoint); }
        catch (Exception ex) { if (!closing) StatusText.Text = ex.GetBaseException().Message; }
        finally { busy = false; Buttons(); }
    }

    private async void OnSend(object sender, RoutedEventArgs e)
    {
        var text = Draft.Text;
        await RunAsync(async bridge =>
        {
            if (replyTo is { } taskId)
            {
                await Task.Run(() => bridge.Reply(taskId, text));
                StatusText.Text = "已回复";
                ResetMode();
            }
            else
            {
                StatusText.Text = "正在发送…";
                var sent = await Task.Run(() => bridge.SendAsync(text, ct: lifetime.Token));
                ShowReceipt(sent);
            }
            // A failed send is retained in history with its id for the Retry button.
            Draft.Clear();
        });
    }

    private void ShowReceipt(Receipt sent)
    {
        StatusText.Text = sent.Detail;
        ConnectionText.Text = sent.TaskId is not null ? "两端已连接" : "本端已就绪";
        if (sent.TaskId is null)
            Messages.SelectedItem = messages.FirstOrDefault(m => !m.Incoming && m.MessageId == sent.MessageId);
    }

    private async void OnRetry(object sender, RoutedEventArgs e)
    {
        if (Messages.SelectedItem is not BridgeMessage { Incoming: false, TaskId: null } row) return;
        await RunAsync(async bridge => ShowReceipt(await Task.Run(() => bridge.SendAsync(row.Body, row.MessageId, lifetime.Token))));
    }

    private async void OnInbox(object sender, RoutedEventArgs e)
    {
        await RunAsync(async bridge =>
        {
            var inbox = await Task.Run(() => bridge.InboxAsync(lifetime.Token));
            LoadHistory(await Task.Run(bridge.Store.History));
            var newest = inbox.Requests.FirstOrDefault() ?? inbox.Replies.LastOrDefault();
            if (newest is not null) Messages.SelectedItem = messages.FirstOrDefault(m => m.Incoming == newest.Incoming && m.MessageId == newest.MessageId);
            StatusText.Text = $"待回复 {inbox.Requests.Count} 条  ·  新答复 {inbox.Replies.Count} 条" +
                (inbox.PeerNotice is null ? "" : "  ·  " + inbox.PeerNotice);
        });
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (mayClose) return;
        e.Cancel = true;
        if (closing) return;
        closing = true;
        lifetime.Cancel();
        try
        {
            if (!ready.Task.IsCompleted) { try { await ready.Task; } catch { } }
            if (endpoint is not null) { endpoint.Changed -= QueueUpdate; await endpoint.DisposeAsync(); }
        }
        finally
        {
            mayClose = true;
            _ = Dispatcher.InvokeAsync(Close);
        }
    }
}
