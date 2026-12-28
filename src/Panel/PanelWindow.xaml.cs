using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Win32;

namespace HarnessBridge.Panel;

public partial class PanelWindow : Window
{
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(2)};
    private readonly DispatcherTimer changes=new(){Interval=TimeSpan.FromMilliseconds(120)};
    private FileSystemWatcher? watch;
    private int changeQueued;
    private static readonly CodexModelChoice Inherit=new("","","沿用原聊天",[],false);
    private sealed record Choice(string? Value,string Name);
    private sealed record Exchange(string Task,string Asker,string Asked,string Question,string Answerer,
        string Answered,string Answer,string Status,string Tone)
    {
        public string Caption=>Task+"   ·   "+Asked;
    }
    private static readonly Choice[] Hosts=RunView.Hosts.Select(h=>new Choice(h.Key,h.Value.Name)).ToArray();
    private readonly Dictionary<string,string> inspected=[];
    private ProjectPanel panel;
    private RunView? view;
    private PlanProgress? snapshot=>view?.Status;
    private string? scope,inspectorKey,chatUrl,chatId,outputKey,actionNotice;
    private bool piSettings,navHidden,compact;
    private readonly PanelFeed feed=new();
    private List<TaskLine> tasks=[],pending=[];
    private List<DeliveredWork> outputs=[];
    private List<ObservedWork> history=[];
    private ILookup<string,ObservedWork>? actions;
    private IOrderedEnumerable<TaskReceipt> Timeline(TaskLine row)=>view!.Receipts(row,
        (actions??=history.Concat(snapshot?.Activity?.LastActions??[]).ToLookup(h=>h.TaskId))[row.Id]);
    private PanelRun? currentRun;
    private string? workspacePath,peerHost,issueTask;
    private long? pendingQuestionEvent;
    private string displayedRun="";
    private string? appliedSearch;
    private long noticeExpires;
    private OutputFile? quickFile;
    private readonly DispatcherTimer searchDelay=new(){Interval=TimeSpan.FromMilliseconds(130)};
    private string Filter=>AttentionRuns.IsChecked==true?"attention":OpenRuns.IsChecked==true?"open":"all";
    private bool refreshing,again,binding,workBinding,modelBinding,closed,scopeOptionsDirty=true,modelLoaded;
    private int selectionVersion;
    private PanelRun? editingDraft;
    private InferenceSettings saved=InferenceSettings.Inherit;
    private List<CodexModelChoice> choices=[];
    private CancellationTokenSource? modelRead;
    private PanelRun? Selected=>RunList.SelectedItem as PanelRun;
    private static Visibility Visible(bool yes)=>yes?Visibility.Visible:Visibility.Collapsed;
    private static string[] Words(string text)=>text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
    private static bool Contains(string? value,string term)=>value?.Contains(term,StringComparison.OrdinalIgnoreCase)==true;

    private (List<T> Rows,bool Searching) Search<T>(List<T> rows,TextBox field,Button clear,FrameworkElement empty,Func<T,string,bool> matches)
    {
        var terms=Words(field.Text);
        bool searching=terms.Length>0;
        if (searching && (field!=WorkSearch || !compact))
            rows=rows.FindAll(row=>terms.All(word=>matches(row,word)));
        clear.Visibility=Visible(field==ModelSearch?searching:field.Text.Length>0);
        empty.Visibility=Visible(rows.Count==0);
        return (rows,searching);
    }

    private static string CountLabel(int count,int total)=>count==total?total.ToString():count+" / "+total;
    private static bool SetItems<T>(ItemsControl control,IReadOnlyList<T> items)
    {
        if (control.ItemsSource is IReadOnlyList<T> old && old.SequenceEqual(items)) return false;
        control.ItemsSource=items;
        return true;
    }
    private static string Clock(DateTimeOffset? time)=>time?.ToLocalTime().ToString("MM-dd HH:mm:ss")??"";

    public PanelWindow(string dataRoot,string? workspace=null)
    {
        panel=new(dataRoot);scope=workspace is null?null:Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        InitializeComponent();
        Icon=BridgeMark.WindowIcon();
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        HostPicker.ItemsSource=Hosts;
        foreach (var tick in new[]{timer,searchDelay,changes}) tick.Tick+=RefreshOnTick;
        Loaded+=async (_,_)=>{ResizeLayout();await RefreshAsync();if(!closed)timer.Start();};
        Closed+=(_,_)=>{closed=true;timer.Stop();changes.Stop();watch?.Dispose();searchDelay.Stop();CancelModelRead();};
    }

    private async void RefreshOnTick(object? sender,EventArgs e)
    {
        if(sender is DispatcherTimer tick && tick!=timer) tick.Stop();
        if(sender==changes) Interlocked.Exchange(ref changeQueued,0);
        await RefreshAsync();
    }

    // A file notification is only a prompt to re-read the board. The database remains the source
    // of truth, and the regular poll recovers from missed notifications or unsupported filesystems.
    private void WatchBoard(PlanProgress? state)
    {
        string? path=state?.Tasks is {Count:>0}?panel.BoardDirectory(state):null;
        if(string.Equals(path,watch?.Path,StringComparison.OrdinalIgnoreCase))return;
        watch?.Dispose();watch=null;
        if(path is null)return;
        try
        {
            watch=new FileSystemWatcher(path){NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.FileName};
            watch.Filters.Add("project.sqlite");
            watch.Filters.Add("project.sqlite-wal");
            watch.Changed+=OnBoardChange;watch.Created+=OnBoardChange;watch.Deleted+=OnBoardChange;
            watch.EnableRaisingEvents=true;
        }
        catch(Exception ex) when(ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            watch?.Dispose();watch=null;
        }
    }

    private void OnBoardChange(object sender,FileSystemEventArgs e)
    {
        if(Interlocked.Exchange(ref changeQueued,1)!=0)return;
        Dispatcher.InvokeAsync(()=>{if(!closed)changes.Start();},DispatcherPriority.Background);
    }

    private async Task RefreshAsync()
    {
        if (closed) return;
        if (refreshing){again=true;return;}
        refreshing=true;
        try
        {
            do
            {
                again=false;
                var current=panel;var folder=scope;var selected=Selected;
                int generation=selectionVersion;
                string filter=Filter,term=RunSearch.Text.Trim();
                bool fetchFolders=scopeOptionsDirty;scopeOptionsDirty=false;
                try
                {
                    var (folders,read)=await Task.Run(()=>(fetchFolders?current.Workspaces():null,feed.Read(current,folder,selected,term,filter,fetchFolders)));
                    if(closed || generation!=selectionVersion){scopeOptionsDirty|=fetchFolders;continue;}
                    binding=true;
                    if(folders is not null) ShowFolders(folders);
                    ShowRun(read,folder);
                }
                catch(Exception ex)
                {
                    scopeOptionsDirty|=fetchFolders;
                    if(!closed && generation==selectionVersion)SyncError(ex.Message);
                }
                finally {binding=false;}
            }while(again && !closed);
        }
        finally {refreshing=false;}
    }

    private void ShowRun(PanelFeed.Readout read,string? folder)
    {
        SetItems(RunList,read.Runs);
        RunList.SelectedItem=read.Current;
        RunCount.Text=CountLabel(read.Runs.Count,read.Total);
        AttentionRuns.Content=read.Attention==0?"需处理":"需处理 "+read.Attention;
        NavEmpty.Visibility=Visible(read.Runs.Count==0 && read.Total!=0);
        (currentRun,view,history)=(read.Current,read.View,read.Events);
        WatchBoard(snapshot);
        workspacePath=currentRun?.Workspace??folder;
        Render(currentRun,workspacePath);
        if(settingsScope!=(workspacePath,displayedRun)) BindSettings(workspacePath);
        else
        {
            if(snapshot?.State!="draft"){ApplyDraft.IsEnabled=false;ApplyDraft.IsChecked=false;editingDraft=null;}
            UpdateSettingsReceipt();
        }
        DataLocationItem.ToolTip="切换数据目录"+Environment.NewLine+panel.DataRoot;
        if (currentRun?.Issue is {} problem) SyncError(problem);
        else
        {
            SyncDot.Fill=Ink.Brush("#14A286");
            SyncLabel.Text="同步于 "+DateTime.Now.ToString("HH:mm:ss");
            if (Environment.TickCount64>noticeExpires)actionNotice=null;
            Notice.Text=actionNotice??(currentRun is {} run?
                "创建于 "+run.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm")+"     ·     版本 "+run.Revision+
                "     ·     "+run.Id[..Math.Min(8,run.Id.Length)]:"选择一个工程查看协作记录");
            Notice.ToolTip=actionNotice??currentRun?.Id;
        }
        Tabs.IsEnabled=true;
    }

    private void SyncError(string message)
    {
        SyncLabel.Text="同步失败";SyncDot.Fill=Ink.Tone("red");
        Notice.Text="未能同步，当前记录可能已过期。"+message;Notice.ToolTip=Notice.Text;
        Alert.Visibility=Visibility.Visible;ProblemText.Text=Notice.Text;
        AlertAction.Visibility=Visibility.Collapsed;
        PrimaryAction.IsEnabled=false;
    }

    private void ShowFolders(List<string> folders)
    {
        if(scope is not null && !folders.Contains(scope,StringComparer.OrdinalIgnoreCase))folders.Add(scope);
        var options=new List<Choice>{new(null,"全部工程")};
        foreach(var group in folders.GroupBy(f=>Path.GetFileName(Path.TrimEndingDirectorySeparator(f)),StringComparer.OrdinalIgnoreCase).OrderBy(g=>g.Key))
            foreach(var path in group)
                options.Add(new(path,group.Key.Length==0?path:group.Count()==1?group.Key:group.Key+" · "+Directory.GetParent(path)?.Name));
        SetItems(WorkspacePicker,options);
        WorkspacePicker.SelectedItem=options.First(o=>string.Equals(o.Value,scope,StringComparison.OrdinalIgnoreCase));
    }

    private void Render(PanelRun? run,string? folder)
    {
        var p=snapshot;
        tasks=view?.Tasks(run!.Origin)??[];
        pending=tasks.FindAll(t=>t.State!="已交付");
        actions=null;
        var key=panel.DataRoot+"/"+run?.Origin+"/"+run?.Id;
        if(displayedRun!=key)
        {
            displayedRun=key;appliedSearch=null;outputKey=null;
            WorkSearch.Clear();OutputSearch.Clear();
            Unfinished.IsChecked=FilesOnly.IsChecked=false;
        }
        string? jump=null;
        if(appliedSearch!=RunSearch.Text)
        {
            appliedSearch=RunSearch.Text;
            var tokens=Words(appliedSearch).ToHashSet(StringComparer.OrdinalIgnoreCase);
            jump=tasks.Find(t=>tokens.Contains(t.Id))?.Id;
            if(jump is not null)
            {
                WorkSearch.Clear();Unfinished.IsChecked=false;
                TasksTab.IsSelected=true;
            }
        }
        var stamp=string.Join(',',p?.Activity?.Revisions.Select(v=>v.Event+"-"+v.Review?.RequestEvent)??[])
            +"/"+string.Join(',',view?.Work.Select(w=>w.CompletionEvent)??[])
            +"/"+string.Join(',',tasks.Where(t=>t.Label=="署名待核对").Select(t=>t.Id));
        if(outputKey!=stamp)
        {
            outputKey=stamp;
            outputs=view?.Outputs()??[];
            ApplyOutputs();
        }
        string folderName=folder is null?"全部工程":Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if(folderName.Length==0)folderName=folder??"工程";
        FolderText.Text=folderName;FolderText.ToolTip=folder;
        FolderButton.IsEnabled=folder is not null;
        TitleText.Text=run?.Project??(RunSearch.Text.Length>0||Filter!="all"?"没有匹配的运行":"还没有运行记录");
        DetailsButton.IsEnabled=p?.Display?.Page is not null;CopyRun.IsEnabled=p is not null;
        pendingQuestionEvent=null;
        Alert.Visibility=Visibility.Collapsed;AlertAction.Visibility=Visibility.Visible;
        if(p is not null && run is not null) RenderBridge(run,p);
        LayoutBanner();
        PopulateTasks(jump);
        RenderQuestions(p);
        NextGrokButton.Visibility=Visible(p?.State=="running" && tasks.Any(t=>t.Host=="grok-build" && t.State=="待领取") &&
            p.Deliveries.Where(d=>d.Host=="grok-build").ToArray() is [var grok] && grok.GrokDesktop?.Stage is (null or "ended"));
    }

    private void RenderBridge(PanelRun run,PlanProgress p)
    {
        int done=tasks.Count-pending.Count;
        var target=tasks.FirstOrDefault(t=>t.Label=="署名待核对")??RunView.Focus(tasks);
        var peers=view!.TargetHosts;
        peerHost=target is not null && peers.Contains(target.Host)?target.Host:peers.FirstOrDefault()??"";
        var peer=p.Deliveries.Find(d=>d.Host==peerHost);
        var route=view.Route(peerHost,tasks);
        OriginIcon.Host=run.CoordinatorHost;OriginName.Text=RunView.Host(run.CoordinatorHost);
        PeerIcon.Host=peerHost;PeerName.Text=peerHost.Length==0?"待分工":RunView.Host(peerHost);
        PeerCaption.Text=peers.Length>1?$"共 {peers.Length} 个协作端":"执行方";
        PeerLink.ToolTip=string.Join("、",peers.Select(RunView.Host))+"  ·  定位工作项";
        PeerLink.IsEnabled=peerHost.Length>0;
        RouteWire.Tone=route.Tone;RouteWire.Sent=route.Out is "已领取" or "已投递";
        SentLabel.Text=route.Out;ReturnLabel.Text=route.Back;
        ReturnLabel.Foreground=Ink.Tone(route.Tone);
        SentLabel.Foreground=RouteWire.Sent?Ink.Tone("blue"):Ink.Tone("gray");
        CountText.Text=done+" / "+tasks.Count;
        CountText.FontSize=tasks.Count>99?11:tasks.Count>9?13:16;
        Dial.Value=tasks.Count==0?0:done/(double)tasks.Count;Dial.Tone=run.Tone;
        var open=p.Activity?.Questions.FirstOrDefault(q=>q.AnswerEvent is null);
        var question=open?.Question;
        bool complete=run.Stage=="complete";
        string HostOf(string id)=>id==p.Coordinator?run.CoordinatorHost:
            view.Peer(id)?.Host??p.Activity?.Members.FirstOrDefault(m=>m.Name==id)?.Host??id;
        Headline.Text=run.Stage switch
        {
            "complete"=>"全部任务已交付",
            _ when target?.Label=="署名待核对"=>target.Id+" 交付署名待核对",
            "working" when target is {State:"已领取"}=>target.Owner+(target.Label=="返工中"?" 正在修订 ":" 已领取 ")+target.Id,
            "question" when question is {} ask=>ask.TaskId+" 等待 "+RunView.Host(HostOf(ask.To))+" 答复",
            "desktop_turn_required" when target?.Host=="grok-build"=>target.Id+" 等待 Grok 桌面接入",
            "waiting" or "ready" or "queued" when target is {State:"待领取"}=>
                target.Id+" 等待 "+target.Owner+(target.Label=="退回待修"?" 返工":" 领取"),
            "ready" when target is {State:"待原负责人续办"}=>target.Id+" 等待 "+target.Owner+" 续办",
            _=>p.Display?.Headline??"计划待确认"
        };
        var activeFiles=complete?outputs.Where(o=>o.IsCurrent).SelectMany(o=>o.Files).Distinct().ToArray():[];
        quickFile=activeFiles is [{CanOpen:true} single]?single:null;
        var latest=complete || run.Stage=="draft" ? default : tasks.Select(t=>(Task:t.Id,Receipt:Timeline(t).FirstOrDefault()))
            .OrderByDescending(item=>item.Receipt?.Time).ThenByDescending(item=>item.Receipt?.Event).FirstOrDefault();
        var recent=latest.Receipt?.Time is {} last?
            last.ToLocalTime().ToString(last.LocalDateTime.Date==DateTime.Today?"HH:mm:ss":"MM-dd HH:mm")+"   "+latest.Task+" · "+latest.Receipt.Text:
            "尚未收到任务动作";
        string subtitle=complete?$"{outputs.Count} 条回执  ·  {activeFiles.Length} 份文件":run.Stage=="draft"?"请在发起聊天中确认计划":recent;
        NextText.Text=subtitle;
        NextText.ToolTip=subtitle+Environment.NewLine+p.Display?.Next;
        PrimaryAction.IsEnabled=true;
        ActionIcon.Kind=complete?(quickFile is null?"box":"file"):run.Attention?"alert":"tasks";
        ActionText.Text=quickFile is not null?"打开 "+quickFile.Name:complete?"查看交付":run.Attention?"定位问题":"查看任务";
        PrimaryAction.ToolTip=quickFile?.Location??ActionText.Text;
        issueTask=target?.Label=="署名待核对"?target.Id:question?.TaskId??target?.Id;
        if (run.Attention)
        {
            string? reason=target?.OwnershipIssue??p.Display?.Problem??peer?.Detail;
            ProblemText.Text=reason??p.Display?.Next??Headline.Text;
            if (run.Stage=="question" && open is not null && target?.OwnershipIssue is null)
            {
                var ask=open.Question;
                pendingQuestionEvent=open.QuestionEvent;
                if(QuestionMessage.Text!=ask.Question)PromptScroll.ScrollToTop();
                QuestionMessage.Text=ask.Question;
                QuestionMark.Host=HostOf(ask.AskedBy);
                QuestionBy.Text=RunView.Host(QuestionMark.Host)+" 提问";
                NextText.Text="答复后由原负责人续办";
            }
            else Alert.Visibility=Visibility.Visible;
        }
    }

    private void RenderQuestions(PlanProgress? p)
    {
        var questions=p?.Activity?.Questions??[];
        var members=questions.Count>0 ? p?.Activity?.Members.ToLookup(m=>m.Name,m=>m.Host) : null;
        var events=questions.Count>0 ? history.ToLookup(h=>h.Event,h=>h.At) : null;
        string HostOf(string id)=>view?.Peer(id)?.Host??members?[id].FirstOrDefault()??(id==p?.Coordinator?p.CoordinatorHost:null)??id;
        string Stamp(long? number)=>number is null?"":events?[number.Value].FirstOrDefault() is {} at?
            "   ·   "+Clock(at):"   ·   #"+number;
        var rows=questions.OrderBy(q=>q.AnswerEvent.HasValue)
            .ThenByDescending(q=>q.AnswerEvent??q.QuestionEvent).Select(q=>
            {
                var data=q.Question;
                string from=HostOf(data.AskedBy),to=HostOf(data.To);
                bool open=q.AnswerEvent is null;
                return new Exchange(data.TaskId,from,RunView.Host(from)+" 提问"+Stamp(q.QuestionEvent),data.Question,
                    to,RunView.Host(to)+(open?" 待答复":" 答复"+Stamp(q.AnswerEvent)),data.Answer??"答复后将由原负责人继续处理。",
                    open?"等待答复":q.AnswerAcknowledged?"答复已读":"已答复",open?"amber":"green");
            }).ToList();
        if(rows.Count==0 && QuestionsTab.IsSelected)TasksTab.IsSelected=true;
        QuestionsTab.Visibility=Visible(rows.Count>0);
        QuestionsTab.Header="问答   "+rows.Count;
        SetItems(Conversations,rows);
        if (rows.Count>0) ConversationPreview.DataContext=rows[0];
        ResizePreview();
    }

    private void ResizePreview()=>ConversationPreview.Visibility=Visible(
        Conversations.Items.Count>0 && Grid.GetRow(Inspector)==0 && ActualHeight>=790 && tasks.Count<=3 &&
        currentRun?.Attention==false && !tasks.Any(t=>t.Label is "退回待修" or "返工中"));

    private void ShowQuestions(object sender,RoutedEventArgs e)=>QuestionsTab.IsSelected=true;

    private void PopulateTasks(string? desired=null)
    {
        Unfinished.IsEnabled=pending.Count>0 && pending.Count!=tasks.Count;
        if(!Unfinished.IsEnabled)Unfinished.IsChecked=false;
        var (visible,searching)=Search(Unfinished.IsChecked==true?pending:tasks,WorkSearch,ClearWork,NoWork,
            (t,w)=>Contains(t.Name,w) || Contains(t.State,w) || Contains(t.Role,w));
        TaskCount.Text="工作项   "+CountLabel(visible.Count,tasks.Count);
        CompactCount.Text=$"{tasks.Count-pending.Count} / {tasks.Count} 已交付";
        LayoutTaskTable();
        EmptyTaskText.Text=currentRun?.Issue??(searching?"没有匹配的工作项。试试其他任务号或负责人。":
            RunSearch.Text.Length>0||Filter!="all"?"试试其他关键词，或清除左侧筛选。":"在发起聊天确认分工后，任务会显示在这里。");
        if(desired is not null) inspected[displayedRun]=desired;
        var current=inspected.GetValueOrDefault(displayedRun);
        var picked=visible.FirstOrDefault(w=>w.Id==current)??RunView.Focus(visible);
        workBinding=true;
        try
        {
            bool changed=SetItems(WorkRows,visible);
            WorkRows.SelectedValue=picked?.Id;
            if (picked is not null && (changed || desired is not null))WorkRows.ScrollIntoView(picked);
        }
        finally {workBinding=false;}
        ShowTask(picked);
    }

    private void ApplyOutputs()
    {
        var files=FilesOnly.IsChecked==true?outputs.FindAll(o=>o.Files.Length>0):outputs;
        var (visible,searching)=Search(files,OutputSearch,ClearOutput,NoOutputs,
            (o,w)=>Contains(o.Heading,w) || Contains(o.Owner,w) || Contains(o.Reference,w) || Contains(o.Result,w)
                || Contains(o.Review,w) || o.Files.Any(f=>Contains(f.Name,w)));
        OutputList.ItemsSource=visible;
        OutputMessage.Text=outputs.Count==0?"尚无交付回执":$"{visible.Count} 条交付回执   ·   {visible.SelectMany(o=>o.Files).Distinct().Count()} 份登记文件";
        OutputPrompt.Text=outputs.Count==0?"原负责人提交后，这里会显示结果和文件。":searching?
            "没有匹配的交付。试试其他任务号、文件名或关键词。":"这次运行还没有登记文件。取消筛选可查看文本交付。";
        OutputScroll.ScrollToTop();
    }
    private void ShowTask(TaskLine? row)
    {
        Inspector.DataContext=row;
        Inspector.Visibility=Visible(row is not null);
        if(snapshot is not {} p || row is null || currentRun is not {} run)return;
        string key=displayedRun+"/"+row.Id;
        if(key!=inspectorKey){Brief.IsExpanded=false;inspectorKey=key;InspectorScroll.ScrollToTop();}
        var (task,planned,detail,peer,_,_)=view!.Rows[row.Id];
        InspectId.Text=row.Id+"   /   "+row.Label;
        string model=peer?.ReportedModel is {} name?"   ·   "+name+(peer.ReportedEffort is {} level?"  /  "+level:""):"";
        InspectOwner.Text=row.Owner+(row.Role==row.Host?"":"   ·   "+row.Role)+model;
        DependencyText.Visibility=Visible(row.Dependencies.Length>0);
        SetItems(DependencyLinks,(task.DependsOn??[]).Select(id=>new Choice(id,
            view.Rows.GetValueOrDefault(id).Line is {} dep ? $"{id} · {dep.Owner} · {dep.State} ›" : id)).ToList());
        bool needsHelp=run.Attention && issueTask==row.Id;
        string? problem=row.OwnershipIssue??detail?.Blocker??(needsHelp?p.Display?.Problem??peer?.Detail??p.Display?.Headline:null);
        string? feedback=row.State!="已交付"?view.Review(row.Id)?.Feedback:null;
        BlockerTitle.Text=problem is not null?"待处理":feedback is not null?"返工反馈":"上次提问";
        BlockerText.Text=problem??feedback??detail?.PreviousBlocker;
        bool featured=needsHelp && pendingQuestionEvent is not null;
        BlockerCard.Visibility=Visible(!string.IsNullOrWhiteSpace(BlockerText.Text) &&
            !(featured && problem==QuestionMessage.Text));
        Resolution.Text=row.Label=="署名待核对"?"请在详细进度中核对任务号、原负责人和提交人。":
            problem is not null?p.Display?.Next:feedback is not null?"由原负责人在当前任务上修订。":"已经答复，等待原负责人续办。";
        BriefText.Text=planned?.Instruction??task.Instruction;AcceptanceText.Text=task.Acceptance;
        var receipts=Timeline(row).Select(r=>featured && r.Event==pendingQuestionEvent && r.Detail==QuestionMessage.Text
            ?r with {Detail=null}:r).ToList();
        SetItems(ReceiptList,receipts);
        LastSeen.Text=Clock(receipts.FirstOrDefault()?.Time);
        NoReceipts.Visibility=Visible(receipts.Count==0);
        chatUrl=detail?.ChatUrl;chatId=detail?.TargetChat;
        if(chatUrl is null && row.Host=="codex" && Guid.TryParse(chatId,out var guid))chatUrl="codex://threads/"+guid.ToString("D");
        TargetText.Text=peer?.CreatedTitle??chatId??"等待宿主返回会话";
        TargetText.ToolTip=chatId;ChatRow.Visibility=Visible(peer is not null || chatId is not null);
        ChatButton.Visibility=Visible(chatUrl is not null);
        string? piFolder=detail?.PiWorkspace;
        string? plannedFolder=p.Workspace??p.Proposal?.Workspace;
        PiFolderRow.Visibility=Visible(row.Host=="pi" && row.Role!=p.Coordinator && plannedFolder is not null);
        PiFolderStatus.Text=piFolder is null?"Pi 计划目录 · 暂无目录回执":
            string.Equals(Path.TrimEndingDirectorySeparator(piFolder),plannedFolder,StringComparison.OrdinalIgnoreCase)
            ?"Pi 工作目录与计划一致":"Pi 工作目录与计划不一致";
        PiFolderPath.Text=piFolder??plannedFolder??"";
        CopyChatButton.Visibility=Visible(chatId is not null);
        PeerSettingsButton.Visibility=Visible(peer is not null || p.Proposal?.Targets.Any(t=>t.Agent==row.Role)==true);
        var latest=outputs.FirstOrDefault(o=>o.TaskId==row.Id);
        LatestResult.DataContext=latest;
        LatestResult.Visibility=Visible(latest is not null);
        ResultHeading.Text=latest?.IsCurrent==false?"上一次交付":"交付摘要";
    }

    private void TaskChanged(object sender,SelectionChangedEventArgs e)
    {
        if(workBinding || WorkRows.SelectedItem is not TaskLine row || currentRun is null)return;
        inspected[displayedRun]=row.Id;
        ShowTask(row);
    }
    private void SelectTask(string? id)
    {
        if (id is null || currentRun is null)return;
        Tabs.SelectedItem=TasksTab;
        WorkSearch.Clear();
        if(!WorkRows.Items.OfType<TaskLine>().Any(t=>t.Id==id))Unfinished.IsChecked=false;
        PopulateTasks(id);
        InspectorScroll.ScrollToTop();
        if (compact)CompactPicker.Focus();else WorkRows.Focus();
    }
    private void VisitDependency(object sender,RoutedEventArgs e)=>SelectTask((sender as Button)?.Tag as string);
    private void ShowOutputs() { OutputSearch.Clear(); FilesOnly.IsChecked=false; ApplyOutputs(); OutputsTab.IsSelected=true; }
    private void InspectOutput(object sender,RoutedEventArgs e)
    {
        ShowOutputs();
        if(WorkRows.SelectedItem is TaskLine row && OutputList.Items.OfType<DeliveredWork>().FirstOrDefault(o=>o.TaskId==row.Id) is {} deliverable)
        {
            OutputList.UpdateLayout();
            (OutputList.ItemContainerGenerator.ContainerFromItem(deliverable) as FrameworkElement)?.BringIntoView();
        }
    }
    private void ShowNotice(string message){actionNotice=message;noticeExpires=Environment.TickCount64+7500;Notice.Text=message;Notice.ToolTip=message;}
    private void InspectSettings(object sender,RoutedEventArgs e)
    {
        if(WorkRows.SelectedItem is not TaskLine row) return;
        HostPicker.SelectedValue=row.Host;
        SettingsTab.IsSelected=true;
    }

    private void WindowResized(object sender,SizeChangedEventArgs e){if(IsLoaded)ResizeLayout();}
    private void LayoutBanner()
    {
        bool focusQuestion=pendingQuestionEvent is not null;
        RunBanner.Visibility=Visible(snapshot is not null && (focusQuestion?!QuestionsTab.IsSelected:ActualHeight>=740 || TasksTab.IsSelected));
        PendingQuestion.Visibility=Visible(focusQuestion);
        RouteGrid.Visibility=Visible(!focusQuestion);
        Headline.TextWrapping=focusQuestion?TextWrapping.Wrap:TextWrapping.NoWrap;
    }
    private void ResizeLayout()
    {
        int nav=navHidden?0:ActualWidth<1030?202:ActualWidth<1210?224:254;
        double width=ActualWidth-nav;
        bool narrow=width<830,shortScreen=ActualHeight<685;
        bool priorCompact=compact;
        compact=narrow && ActualHeight<796;
        if(priorCompact!=compact && WorkSearch.Text.Length>0)PopulateTasks();
        LayoutBanner();
        Navigation.Visibility=Visible(nav>0);
        NavWidth.Width=new GridLength(nav);
        Navigation.Padding=nav<220?new Thickness(10,16,10,10):new Thickness(15,19,15,13);
        MainBody.Margin=new Thickness(narrow?15:26,shortScreen?9:17,narrow?15:26,shortScreen?5:10);
        FolderActionLabel.Visibility=Visible(width>770);
        KeyHint.Visibility=Visible(nav>=225 && RunSearch.Text.Length==0);
        TitleText.FontSize=narrow?21:26;
        double gap=shortScreen?6:13;
        RunBanner.Margin=new Thickness(0,shortScreen?8:17,0,shortScreen?3:9);
        PendingQuestion.Margin=new Thickness(narrow?12:19,gap,narrow?12:19,gap);
        QuestionMessage.FontSize=narrow?15:17;
        PromptScroll.MaxHeight=shortScreen?72:96;
        RouteGrid.Margin=new Thickness(narrow?7:18,gap,narrow?7:18,gap);
        RunSummary.Margin=new Thickness(0,gap,0,gap);
        SummaryCol.Width=new GridLength(width<930?1.25:1,GridUnitType.Star);
        RunSummary.Padding=new Thickness(narrow?11:20,0,narrow?9:17,0);
        Gauge.Visibility=Visible(width>=702);
        OriginCaption.Visibility=PeerCaption.Visibility=NextText.Visibility=Visible(!shortScreen);
        Headline.FontSize=narrow?14:17;
        Tabs.Padding=new Thickness(0,gap,0,0);
        TasksCol.Width=new GridLength(narrow?1:1.03,GridUnitType.Star);
        InspectorCol.Width=narrow?new GridLength(0):new GridLength(1,GridUnitType.Star);
        TasksHeight.Height=compact?new GridLength(49):new GridLength(narrow?4:1,GridUnitType.Star);
        InspectorHeight.Height=narrow?new GridLength(5,GridUnitType.Star):new GridLength(0);
        Grid.SetRow(Inspector,narrow?1:0);Grid.SetColumn(Inspector,narrow?0:1);
        ResizePreview();
        LayoutTaskTable();
        if(!compact && WorkRows.SelectedItem is TaskLine selected)WorkRows.ScrollIntoView(selected);
    }
    private void LayoutTaskTable()
    {
        bool empty=NoWork.Visibility==Visibility.Visible;
        TableCard.Visibility=Visible(!compact || empty);
        CompactRow.Visibility=Visible(compact && !empty);
        WorkSearchBox.Visibility=Visible(!compact && (tasks.Count>=5 || WorkSearch.Text.Length>0 || WorkSearch.IsKeyboardFocusWithin));
        Grid.SetColumnSpan(TaskTable,empty?2:1);
        Grid.SetRowSpan(TaskTable,empty?2:1);
        TaskTable.Margin=empty?new Thickness(0):Grid.GetRow(Inspector)==1?new Thickness(0,0,0,9):new Thickness(0,0,15,0);
    }
    private void ToggleNavigation(object sender,RoutedEventArgs e){navHidden=!navHidden;ResizeLayout();}
    private async void KeyPressed(object sender,KeyEventArgs e)
    {
        if (e.Key==Key.F5){e.Handled=true;scopeOptionsDirty=true;await RefreshAsync();return;}
        if(ModelMenu.IsOpen)return;
        if(e.Key==Key.Escape && Keyboard.FocusedElement is TextBox search)
        {
            e.Handled=true;search.Clear();
            return;
        }
        if (Keyboard.Modifiers!=ModifierKeys.Control)return;
        if(e.Key==Key.B){e.Handled=true;ToggleNavigation(this,e);}
        else if(e.Key is Key.F or Key.K)
        {
            e.Handled=true;
            if(e.Key==Key.K){navHidden=false;ResizeLayout();FocusSearch(RunSearch);}
            else if(TasksTab.IsSelected && compact)CompactPicker.IsDropDownOpen=true;
            else if(SettingsTab.IsSelected && ModelPicker.IsVisible && ModelPicker.IsEnabled)OpenModelPicker(this,e);
            else if(TasksTab.IsSelected){WorkSearchBox.Visibility=Visibility.Visible;FocusSearch(WorkSearch);}
            else if(OutputsTab.IsSelected)FocusSearch(OutputSearch);
        }
        else if(e.Key is >=Key.D1 and <=Key.D4 &&
            Tabs.Items.OfType<TabItem>().Where(i=>i.Visibility==Visibility.Visible).ElementAtOrDefault(e.Key-Key.D1) is {} tab)
        { e.Handled=true;tab.IsSelected=true; }
    }
    private static void FocusSearch(TextBox field)
    {
        field.Focus();
        field.SelectAll();
    }
    private void ClearField(object sender,RoutedEventArgs e)
    {
        if (sender is not Button { CommandTarget:TextBox field }) return;
        field.Clear();
        field.Focus();
    }
    private async void FilterRuns(object sender,RoutedEventArgs e)
    {
        if (!IsLoaded || binding && (sender==RunList || sender==WorkspacePicker)) return;
        if (sender==WorkspacePicker)
        {
            if (WorkspacePicker.SelectedItem is not Choice item || string.Equals(item.Value,scope,StringComparison.OrdinalIgnoreCase)) return;
            scope=item.Value;
        }
        else actionNotice=null;
        selectionVersion++;
        if (sender!=RunSearch) { await RefreshAsync(); return; }
        KeyHint.Visibility=Visible(RunSearch.Text.Length==0 && NavWidth.Width.Value>=225);
        ClearSearch.Visibility=Visible(RunSearch.Text.Length>0);
        searchDelay.Stop();searchDelay.Start();
    }
    private void ResetFilter(object sender,RoutedEventArgs e){RunSearch.Clear();AllRuns.IsChecked=true;}
    private void FilterItems(object sender,RoutedEventArgs e)
    {
        if (sender is TextBox && (!IsLoaded || (sender==ModelSearch ? modelBinding : binding))) return;
        if (sender==ModelSearch) ShowModels(keepSearch:true);
        else if (sender==WorkSearch || sender==Unfinished) PopulateTasks();
        else ApplyOutputs();
    }
    private void PeerSelected(object sender,RoutedEventArgs e)=>SelectTask(RunView.Focus(tasks.Where(t=>t.Host==peerHost))?.Id);
    private void ActionClicked(object sender,RoutedEventArgs e)
    {
        if (sender==PrimaryAction && currentRun?.Stage=="complete")
        {
            if (quickFile is not null) OpenResource(quickFile,e);
            else ShowOutputs();
            return;
        }
        SelectTask(issueTask);
        if (BlockerCard.IsVisible) BlockerCard.BringIntoView();
    }
    private void CopyText(object sender,RoutedEventArgs e)
    {
        try
        {
            var (text,notice)=sender switch
            {
                Button { Tag:string result } => (result,"已复制交付内容。"),
                _ when sender==CopyChatButton => (chatId,"已复制目标聊天编号。"),
                _ when sender==CopyRun && currentRun is {} run && snapshot is not null =>
                    (StatusSummary(run),"已复制运行编号、负责人和最近动作。"),
                _ => (null,null)
            };
            if (text is null) return;
            Clipboard.SetText(text);
            ShowNotice(notice!);
        }
        catch(Exception ex){ShowNotice(ex.Message);}
    }

    private string StatusSummary(PanelRun run)
    {
        var header=new[]{run.Project+"   ·   "+Headline.Text,"Bifrost "+run.Id,run.Route};
        return string.Join(Environment.NewLine,header.Concat(tasks.Select(row=>
        {
            var last=Timeline(row).FirstOrDefault();
            return $"{row.Id}  {row.Owner}  {row.Label}   {Clock(last?.Time)}  {last?.Text}";
        })));
    }
    private async void WorkspaceOpened(object sender,EventArgs e){scopeOptionsDirty=true;await RefreshAsync();}
    private async void ManualRefresh(object sender,RoutedEventArgs e){actionNotice=null;scopeOptionsDirty=true;await RefreshAsync();}
    private void ChooseFolder(object sender,RoutedEventArgs e)
    {
        bool data=sender==DataLocationItem;
        var dialog=new OpenFolderDialog { Title=data?"选择包含 Bifrost 任务板的数据目录":"选择工程目录" };
        if (dialog.ShowDialog(this)==true)
            ChangeScope(data?new ProjectPanel(dialog.FolderName):panel,data?null:dialog.FolderName);
    }
    private async void ChangeScope(ProjectPanel next,string? folder)
    {panel=next;scope=folder;scopeOptionsDirty=true;settingsScope=null;actionNotice=null;selectionVersion++;await RefreshAsync();}
    private async void OpenResource(object sender,RoutedEventArgs e)
    {
        try
        {
            static ProcessStartInfo Shell(string path)=>new(path){UseShellExecute=true};
            ProcessStartInfo? Missing(string message) { ShowNotice(message);return null; }
            var source=panel;
            var start=((sender as Button)?.Tag??sender) switch
            {
                string path => Path.IsPathFullyQualified(path) && File.Exists(path)
                    ? new ProcessStartInfo("explorer.exe"){UseShellExecute=false,Arguments=$"/select,\"{Path.GetFullPath(path)}\""}
                    : Missing("文件已移动或当前无法访问。"+path),
                _ when sender==FolderButton => workspacePath is {} folder && Path.IsPathFullyQualified(folder) &&
                    !new Uri(folder).IsUnc && Directory.Exists(folder) ? Shell(folder) : Missing("本地工程目录已移动或无法访问。"),
                _ when sender==DetailsButton && currentRun is {} run => Shell(await Task.Run(()=>source.Details(run))),
                _ when sender==ChatButton && Uri.TryCreate(chatUrl,UriKind.Absolute,out var uri) && uri.Scheme=="codex" => Shell(uri.AbsoluteUri),
                OutputFile {CanOpen:true} file => !File.Exists(file.Path) ? Missing("此交付文件已移动。"+file.Path) :
                    await file.MatchesReceiptAsync() ? Shell(file.Path) : Missing("当前磁盘文件与这次回执的 SHA-256 不一致。可用“定位文件”核对版本。"),
                _ => null
            };
            if (start is not null) Process.Start(start)?.Dispose();
        }
        catch (Exception ex) {ShowNotice((sender==DetailsButton?"打开进度页失败。":"")+ex.Message);}
    }
}
