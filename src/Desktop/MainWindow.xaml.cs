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
    private ObservableCollection<BridgeMessage> messages = [];
    private readonly CancellationTokenSource lifetime = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Endpoint? endpoint;
    private string? replyTo;
    private BridgeMessage? Selected => Messages.SelectedItem as BridgeMessage;
    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private BridgeMessage? Find(bool incoming,string id) => messages.FirstOrDefault(m => m.Incoming==incoming && m.MessageId==id);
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
        var prior = Find(row.Incoming,row.MessageId);
        if (prior is null) messages.Insert(0, row);
        else
        {
            bool selected = ReferenceEquals(Selected, prior);
            messages[messages.IndexOf(prior)] = row;
            if (selected) Messages.SelectedItem = row;
        }
    }

    private void LoadHistory(IEnumerable<BridgeMessage> rows, BridgeMessage? focus=null)
    {
        focus ??= Selected;
        Messages.ItemsSource = messages = new(rows);
        if (focus is not null) Messages.SelectedItem = Find(focus.Incoming,focus.MessageId);
    }

    private void OnSelection(object sender, SelectionChangedEventArgs e)
    {
        if (DetailPanel is null) return;
        var row = Selected;
        DetailPanel.Visibility = Visible(row is not null);
        DetailBody.Text = row?.Reply is {} reply ? $"{row.Body}\n\n回复\n{reply}" : row?.Body ?? "";
        ReplyButton.Visibility = Visible(row is { Incoming: true, Reply: null });
        RetryButton.Visibility = Visible(row is { Incoming: false, TaskId: null });
        Buttons();
    }

    private void OnReplyMode(object sender, RoutedEventArgs e)
    {
        if (sender == CancelReplyButton) Compose(null);
        else if (Selected is { Incoming:true, Reply:null } row) Compose(row);
    }

    private void Compose(BridgeMessage? row)
    {
        replyTo = row?.TaskId;
        ComposeLabel.Text = row?.Preview is {} text ? "回复 · " + text[..Math.Min(24,text.Length)] : "写消息";
        CancelReplyButton.Visibility = Visible(row is not null);
        SendButton.Content = row is null ? "发送" : "发送回复";
        if (row is not null) Draft.Focus();
    }

    private void OnDraft(object sender, TextChangedEventArgs e) => Buttons();
    private void Buttons()
    {
        if (SendButton is null) return;
        bool enabled = endpoint is not null && !busy && !closing;
        SendButton.IsEnabled = enabled && !string.IsNullOrWhiteSpace(Draft.Text);
        InboxButton.IsEnabled = ReplyButton.IsEnabled = RetryButton.IsEnabled = CancelReplyButton.IsEnabled = enabled;
        Draft.IsReadOnly = busy;
    }

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (busy || closing || endpoint is not {} bridge) return;
        var retry = sender == RetryButton ? Selected : null;
        if (sender == RetryButton && retry is not { Incoming:false, TaskId:null }) return;
        busy = true;
        Buttons();
        try
        {
            if (sender == InboxButton)
            {
                var inbox = await Task.Run(() => bridge.InboxAsync(lifetime.Token));
                LoadHistory(await Task.Run(bridge.Store.History), inbox.Requests.FirstOrDefault() ?? inbox.Replies.LastOrDefault());
                StatusText.Text = $"待回复 {inbox.Requests.Count} 条  ·  新答复 {inbox.Replies.Count} 条" +
                    (inbox.PeerNotice is null ? "" : "  ·  " + inbox.PeerNotice);
                return;
            }

            var text = retry?.Body ?? Draft.Text;
            if (retry is null && replyTo is {} taskId)
            {
                await Task.Run(() => bridge.Reply(taskId,text));
                StatusText.Text = "已回复";
                Compose(null);
            }
            else
            {
                if (retry is null) StatusText.Text = "正在发送…";
                var sent = await Task.Run(() => bridge.SendAsync(text,retry?.MessageId,lifetime.Token));
                StatusText.Text = sent.Detail;
                ConnectionText.Text = sent.TaskId is not null ? "两端已连接" : "本端已就绪";
                if (sent.TaskId is null) Messages.SelectedItem = Find(false,sent.MessageId);
            }
            // Retry uses the saved message, leaving any draft in the editor untouched.
            if (retry is null) Draft.Clear();
        }
        catch (Exception ex) { if (!closing) StatusText.Text = ex.GetBaseException().Message; }
        finally { busy = false; Buttons(); }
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
            await Ready.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (endpoint is not null) { endpoint.Changed -= QueueUpdate; await endpoint.DisposeAsync(); }
        }
        finally { mayClose = true; _ = Dispatcher.InvokeAsync(Close); }
    }
}
