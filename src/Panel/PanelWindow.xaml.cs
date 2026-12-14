using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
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
    private sealed record Depth(string? Value,string Name);
    private sealed record HostOption(string Id,string Name);
    private sealed record FolderOption(string? Path,string Name);
    private sealed record Dependency(string Id,string Caption);
    private sealed record Exchange(string Task,string Asker,string Asked,string Question,string Answerer,
        string Answered,string Answer,string Status,string Tone);
    private static readonly HostOption[] Hosts=[new("codex","Codex"),new("antigravity","Antigravity"),new("pi","Pi Agent"),new("grok-build","Grok 桌面")];
    private readonly Dictionary<(string,string),string> inspected=[];
    private ProjectPanel panel;
    private PlanProgress? snapshot;
    private string? scope,settingsFolder,settingsRun,inspectorKey,chatUrl,chatId,outputKey,actionNotice;
    private bool settingsBound,piSettings,navHidden,compact;
    private readonly PanelFeed feed=new();
    private List<TaskLine> tasks=[];
    private List<DeliveredWork> outputs=[];
    private List<ObservedWork> history=[];
    private Dictionary<string,List<TaskReceipt>> timelines=[];
    private PanelRun? currentRun;
    private string? workspacePath,peerHost,issueTask;
    private string? displayedRun,appliedSearch;
    private long noticeExpires;
    private OutputFile? quickFile;
    private readonly DispatcherTimer searchDelay=new(){Interval=TimeSpan.FromMilliseconds(130)};
    private string Filter=>AttentionRuns.IsChecked==true?"attention":OpenRuns.IsChecked==true?"open":"all";
    private bool refreshing,again,binding,workBinding,modelBinding,closed,scopeOptionsDirty=true,modelLoaded;
    private int selectionVersion,modelVersion;
    private PanelRun? editingDraft;
    private InferenceSettings saved=InferenceSettings.Inherit;
    private List<CodexModelChoice> choices=[];
    private CancellationTokenSource? modelRead;
    private PanelRun? Selected=>RunList.SelectedItem as PanelRun;
    private static Visibility Visible(bool yes)=>yes?Visibility.Visible:Visibility.Collapsed;
    private static string Clock(DateTimeOffset? time)=>time?.ToLocalTime().ToString("MM-dd HH:mm:ss")??"";

    public PanelWindow(string dataRoot,string? workspace=null)
    {
        panel=new(dataRoot);scope=workspace is null?null:Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        InitializeComponent();
        Icon=BridgeMark.WindowIcon();
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        HostPicker.ItemsSource=Hosts;
        searchDelay.Tick+=async (_,_)=>{searchDelay.Stop();await RefreshAsync();};
        Loaded+=async (_,_)=>{ResizeLayout();await RefreshAsync();if(!closed)timer.Start();};
        timer.Tick+=async (_,_)=>await RefreshAsync();
        changes.Tick+=async (_,_)=>
        {
            changes.Stop();
            Interlocked.Exchange(ref changeQueued,0);
            await RefreshAsync();
        };
        Closed+=(_,_)=>{closed=true;timer.Stop();changes.Stop();watch?.Dispose();searchDelay.Stop();modelRead?.Cancel();};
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
                    if(RunList.ItemsSource is not List<PanelRun> old || !old.SequenceEqual(read.Runs))
                        RunList.ItemsSource=read.Runs;
                    RunList.SelectedItem=read.Current;
                    RunCount.Text=read.Runs.Count==read.Total?read.Total.ToString():read.Runs.Count+" / "+read.Total;
                    AttentionRuns.Content=read.Attention==0?"需处理":"需处理 "+read.Attention;
                    NavEmpty.Visibility=Visible(read.Runs.Count==0 && read.Total!=0);
                    currentRun=read.Current;
                    snapshot=read.Status;history=read.Events;
                    WatchBoard(snapshot);
                    workspacePath=currentRun?.Workspace??folder;
                    Render(currentRun,snapshot,workspacePath);
                    if(!settingsBound || settingsFolder!=workspacePath || settingsRun!=currentRun?.Id)
                        BindSettings(workspacePath,currentRun,snapshot);
                    else
                    {
                        if(snapshot?.State!="draft"){ApplyDraft.IsEnabled=false;ApplyDraft.Visibility=Visibility.Collapsed;ApplyDraft.IsChecked=false;editingDraft=null;}
                        UpdateSettingsReceipt();
                    }
                    DataLocationItem.ToolTip="切换数据目录"+Environment.NewLine+current.DataRoot;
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

    private void SyncError(string message)
    {
        SyncLabel.Text="同步失败";SyncDot.Fill=Ink.Tone("red");
        Notice.Text="未能同步，当前记录可能已过期。"+message;Notice.ToolTip=Notice.Text;
        Alert.Visibility=Visibility.Visible;ProblemText.Text=Notice.Text;ProblemText.ToolTip=Notice.Text;
        AlertAction.Visibility=Visibility.Collapsed;
        PrimaryAction.IsEnabled=false;
    }

    private void ShowFolders(List<string> folders)
    {
        if(scope is not null && !folders.Contains(scope,StringComparer.OrdinalIgnoreCase))folders.Add(scope);
        var options=new List<FolderOption>{new(null,"全部工程")};
        foreach(var group in folders.GroupBy(f=>Path.GetFileName(Path.TrimEndingDirectorySeparator(f)),StringComparer.OrdinalIgnoreCase).OrderBy(g=>g.Key))
            foreach(var path in group)
                options.Add(new(path,group.Key.Length==0?path:group.Count()==1?group.Key:group.Key+" · "+Directory.GetParent(path)?.Name));
        if(WorkspacePicker.ItemsSource is not List<FolderOption> old || !old.SequenceEqual(options))WorkspacePicker.ItemsSource=options;
        WorkspacePicker.SelectedItem=options.First(o=>string.Equals(o.Path,scope,StringComparison.OrdinalIgnoreCase));
    }

    private void Render(PanelRun? run,PlanProgress? p,string? folder)
    {
        tasks=p is null?[]:RunView.Tasks(p,run!.Origin);
        var actions=history.ToLookup(h=>h.TaskId);
        timelines=p is null?[]:tasks.ToDictionary(t=>t.Id,t=>RunView.Receipts(p,t,actions[t.Id]));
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
            var tokens=appliedSearch.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            jump=tasks.FirstOrDefault(t=>tokens.Contains(t.Id,StringComparer.OrdinalIgnoreCase))?.Id;
            if(jump is not null && run is not null)
            {
                WorkSearch.Clear();Unfinished.IsChecked=false;
                inspected[(run.Origin,run.Id)]=jump;
                TasksTab.IsSelected=true;
            }
        }
        var stamp=(run?.Origin??"")+"/"+run?.Id+"/"+string.Join(',',p?.Activity?.Revisions.Select(v=>v.Event+"-"+v.Review?.RequestEvent)??[])
            +"/"+string.Join(',',p?.Chat.Work.Select(w=>w.CompletionEvent)??[])
            +"/"+string.Join(',',tasks.Where(t=>t.Label=="署名待核对").Select(t=>t.Id));
        if(outputKey!=stamp)
        {
            outputKey=stamp;
            outputs=p is null?[]:RunView.Outputs(p);
            ApplyOutputs();
        }
        string folderName=folder is null?"全部工程":Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if(folderName.Length==0)folderName=folder??"工程";
        FolderText.Text=folderName;FolderText.ToolTip=folder;
        FolderButton.IsEnabled=folder is not null;
        TitleText.Text=run?.Project??(RunSearch.Text.Length>0||Filter!="all"?"没有匹配的运行":"还没有运行记录");
        TitleText.ToolTip=TitleText.Text;
        DetailsButton.IsEnabled=p?.Display?.Page is not null;CopyRun.IsEnabled=p is not null;
        LayoutBanner();
        Alert.Visibility=Visibility.Collapsed;AlertAction.Visibility=Visibility.Visible;
        if(p is not null && run is not null) RenderBridge(run,p);
        PopulateTasks(jump);
        RenderQuestions(p);
        NextGrokButton.Visibility=Visible(p?.State=="running" && p.Deliveries.Count(d=>d.Host=="grok-build")==1 && tasks.Any(t=>t.Host=="grok-build" && t.State=="待领取") &&
            p.Deliveries.Single(d=>d.Host=="grok-build").GrokDesktop?.Stage is (null or "ended"));
    }

    private void RenderBridge(PanelRun run,PlanProgress p)
    {
        int done=tasks.Count(t=>t.State=="已交付");
        var target=tasks.FirstOrDefault(t=>t.Label=="署名待核对")??RunView.Focus(tasks);
        var peers=p.Deliveries.Select(d=>d.Host).Concat(p.Proposal?.Targets.Select(t=>t.Host)??[]).Distinct().ToList();
        peerHost=target is not null && peers.Contains(target.Host)?target.Host:peers.FirstOrDefault()??"";
        var peer=p.Deliveries.FirstOrDefault(d=>d.Host==peerHost);
        var route=RunView.Route(p,peerHost,tasks);
        OriginIcon.Host=run.CoordinatorHost;OriginName.Text=RunView.Host(run.CoordinatorHost);
        OriginCaption.Text="发起方";
        PeerIcon.Host=peerHost;PeerName.Text=peerHost.Length==0?"待分工":RunView.Host(peerHost);
        PeerCaption.Text=peers.Count>1?$"共 {peers.Count} 个协作端":"执行方";
        PeerLink.ToolTip=string.Join("、",peers.Select(RunView.Host))+"  ·  定位工作项";
        PeerLink.IsEnabled=peerHost.Length>0;
        RouteWire.Tone=route.Tone;RouteWire.Sent=route.Out is "已领取" or "已投递";
        SentLabel.Text=route.Out;ReturnLabel.Text=route.Back;
        ReturnLabel.Foreground=Ink.Tone(route.Tone);
        SentLabel.Foreground=RouteWire.Sent?Ink.Tone("blue"):Ink.Tone("gray");
        CountText.Text=done+" / "+tasks.Count;
        CountText.FontSize=tasks.Count>99?11:tasks.Count>9?13:16;
        Dial.Value=tasks.Count==0?0:done/(double)tasks.Count;Dial.Tone=run.Tone;
        var stage=run.Stage;
        string headline=p.Display?.Headline??"计划待确认";
        bool complete=stage=="complete";
        if (complete)headline="全部任务已交付";
        else if(target?.Label=="署名待核对")headline=target.Id+" 交付署名待核对";
        else if (stage=="working" && target is {State:"已领取"})
            headline=target.Label=="返工中"?target.Owner+" 正在修订 "+target.Id:target.Owner+" 已领取 "+target.Id;
        else if(stage=="question" && p.Activity?.Questions.FirstOrDefault(q=>q.AnswerEvent is null)?.Question is {} ask)
        {
            var to=ask.To==p.Coordinator?RunView.Host(run.CoordinatorHost):RunView.Host(p.Deliveries.FirstOrDefault(d=>d.Agent==ask.To)?.Host??ask.To);
            headline=ask.TaskId+" 等待 "+to+" 答复";
        }
        else if(stage=="desktop_turn_required" && target?.Host=="grok-build") headline=target.Id+" 等待 Grok 桌面接入";
        else if(stage is "waiting" or "ready" or "queued" && target is {State:"待领取"})
            headline=target.Id+" 等待 "+target.Owner+(target.Label=="退回待修"?" 返工":" 领取");
        else if(stage=="ready" && target is {State:"待原负责人续办"})headline=target.Id+" 等待 "+target.Owner+" 续办";
        Headline.Text=headline;Headline.ToolTip=headline;
        var activeFiles=outputs.Where(o=>o.IsCurrent).SelectMany(o=>o.Files).Distinct().ToArray();
        quickFile=complete && activeFiles is [{CanOpen:true} single]?single:null;
        var latest=timelines.Select(item=>(Task:item.Key,Receipt:item.Value.FirstOrDefault()))
            .OrderByDescending(item=>item.Receipt?.Time).ThenByDescending(item=>item.Receipt?.Event).FirstOrDefault();
        var recent=latest.Receipt?.Time is {} last?
            last.ToLocalTime().ToString(last.LocalDateTime.Date==DateTime.Today?"HH:mm:ss":"MM-dd HH:mm")+"   "+latest.Task+" · "+latest.Receipt.Text:
            "尚未收到任务动作";
        string subtitle=complete?$"{outputs.Count} 条回执  ·  {activeFiles.Length} 份文件":stage=="draft"?"请在发起聊天中确认计划":recent;
        NextText.Text=subtitle;
        NextText.ToolTip=subtitle+Environment.NewLine+p.Display?.Next;
        PrimaryAction.IsEnabled=true;
        ActionIcon.Kind=complete?(quickFile is null?"box":"file"):run.Attention?"alert":"tasks";
        ActionText.Text=quickFile is not null?"打开 "+quickFile.Name:complete?"查看交付":run.Attention?"定位问题":"查看任务";
        PrimaryAction.ToolTip=quickFile?.Location??ActionText.Text;
        issueTask=target?.Label=="署名待核对"?target.Id:p.Activity?.Questions.FirstOrDefault(q=>q.AnswerEvent is null)?.Question.TaskId??target?.Id;
        if (run.Attention)
        {
            string? reason=target?.OwnershipIssue??p.Display?.Problem??peer?.Detail;
            ProblemText.Text=reason??p.Display?.Next??headline;
            ProblemText.ToolTip=ProblemText.Text;
            Alert.Visibility=Visibility.Visible;
        }
    }

    private void RenderQuestions(PlanProgress? p)
    {
        string HostOf(string id)=>p?.Deliveries.FirstOrDefault(d=>d.Agent==id)?.Host??
            p?.Activity?.Members.FirstOrDefault(m=>m.Name==id)?.Host??(id==p?.Coordinator?p.CoordinatorHost:null)??id;
        string Stamp(long? number)=>number is null?"":history.FirstOrDefault(h=>h.Event==number)?.At is {} at?
            "   ·   "+Clock(at):"   ·   #"+number;
        var rows=(p?.Activity?.Questions??[]).OrderBy(q=>q.AnswerEvent.HasValue)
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
        QuestionCount.Text="问答   "+rows.Count;
        if(Conversations.ItemsSource is not List<Exchange> old || !old.SequenceEqual(rows))
            Conversations.ItemsSource=rows;
        if(rows.FirstOrDefault() is {} top)
        {
            AskerMark.Host=top.Asker;AnswererMark.Host=top.Answerer;
            AskerCaption.Text=top.Task+"   ·   "+top.Asked;AnswererCaption.Text=top.Answered;
            AskBrief.Text=top.Question;AnswerBrief.Text=top.Answer;
        }
        ResizePreview();
    }

    private void ResizePreview()=>ConversationPreview.Visibility=Visible(
        Conversations.Items.Count>0 && Grid.GetRow(Inspector)==0 && ActualHeight>=790 && tasks.Count<=3 &&
        currentRun?.Attention==false && !tasks.Any(t=>t.Label is "退回待修" or "返工中"));

    private void ShowQuestions(object sender,RoutedEventArgs e)=>QuestionsTab.IsSelected=true;

    private void PopulateTasks(string? desired=null)
    {
        var run=currentRun;
        var pending=tasks.Where(t=>t.State!="已交付").ToList();
        Unfinished.IsEnabled=pending.Count>0 && pending.Count!=tasks.Count;
        Unfinished.Visibility=Visible(Unfinished.IsEnabled);
        if(!Unfinished.IsEnabled)Unfinished.IsChecked=false;
        var visible=Unfinished.IsChecked==true?pending:tasks;
        string[] terms=WorkSearch.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(terms.Length>0 && !compact)
            visible=visible.Where(t=>terms.All(word=>(t.Name+" "+t.State+" "+t.Role).Contains(word,StringComparison.OrdinalIgnoreCase))).ToList();
        ClearWork.Visibility=Visible(WorkSearch.Text.Length>0);
        TaskCount.Text="工作项   "+(visible.Count==tasks.Count?visible.Count.ToString():visible.Count+" / "+tasks.Count);
        CompactCount.Text=tasks.Count(t=>t.State=="已交付")+" / "+tasks.Count+" 已交付";
        NoWork.Visibility=Visible(visible.Count==0);
        LayoutTaskTable();
        EmptyTaskText.Text=run?.Issue??(terms.Length>0?"没有匹配的工作项。试试其他任务号或负责人。":
            RunSearch.Text.Length>0||Filter!="all"?"试试其他关键词，或清除左侧筛选。":"在发起聊天确认分工后，任务会显示在这里。");
        var current=desired??(run is not null && inspected.TryGetValue((run.Origin,run.Id),out var savedTask)?savedTask:null);
        var picked=visible.FirstOrDefault(w=>w.Id==current)??RunView.Focus(visible);
        workBinding=true;
        try
        {
            bool changed=WorkRows.ItemsSource is not List<TaskLine> old || !old.SequenceEqual(visible);
            if (changed) WorkRows.ItemsSource=CompactPicker.ItemsSource=visible;
            WorkRows.SelectedValue=CompactPicker.SelectedValue=picked?.Id;
            if (picked is not null && (changed || desired is not null))WorkRows.ScrollIntoView(picked);
        }
        finally {workBinding=false;}
        ShowTask(picked);
    }

    private void ApplyOutputs()
    {
        var visible=FilesOnly.IsChecked==true?outputs.Where(o=>o.Files.Length>0).ToList():outputs;
        var terms=OutputSearch.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(terms.Length>0)
            visible=visible.Where(o=>terms.All(word=>(o.Heading+" "+o.Owner+" "+o.Reference+" "+o.Result+" "+o.Review)
                .Contains(word,StringComparison.OrdinalIgnoreCase) || o.Files.Any(f=>f.Name.Contains(word,StringComparison.OrdinalIgnoreCase)))).ToList();
        ClearOutput.Visibility=Visible(OutputSearch.Text.Length>0);
        OutputList.ItemsSource=visible;
        OutputMessage.Text=outputs.Count==0?"尚无交付回执":$"{visible.Count} 条交付回执   ·   {visible.SelectMany(o=>o.Files).Distinct().Count()} 份登记文件";
        NoOutputs.Visibility=Visible(visible.Count==0);
        OutputPrompt.Text=outputs.Count==0?"原负责人提交后，这里会显示结果和文件。":terms.Length>0?
            "没有匹配的交付。试试其他任务号、文件名或关键词。":"这次运行还没有登记文件。取消筛选可查看文本交付。";
        OutputScroll.ScrollToTop();
    }
    private void ShowTask(TaskLine? row)
    {
        var run=currentRun;var p=snapshot;
        Inspector.Visibility=Visible(row is not null);
        if(p is null || row is null || run is null)return;
        string key=run.Origin+"/"+run.Id+"/"+row.Id;
        if(key!=inspectorKey){Brief.IsExpanded=false;inspectorKey=key;InspectorScroll.ScrollToTop();}
        var work=p.Tasks?.FirstOrDefault(t=>t.Task.Id==row.Id);
        var task=work?.Task??p.Proposal?.Tasks.FirstOrDefault(t=>t.Id==row.Id);
        var planned=p.Division?.Tasks.FirstOrDefault(t=>t.Id==row.Id);
        var detail=p.Chat.Work.FirstOrDefault(w=>w.TaskId==row.Id);
        var peer=p.Deliveries.FirstOrDefault(d=>d.Agent==row.Role);
        InspectId.Text=row.Id+"   /   "+row.Label;InspectTitle.Text=row.Title;InspectTitle.ToolTip=row.Title;
        InspectMark.Host=row.Host;
        string model=peer?.ReportedModel is {} name?"   ·   "+name+(peer.ReportedEffort is {} level?"  /  "+level:""):"";
        InspectOwner.Text=row.Owner+(row.Role==row.Host?"":"   ·   "+row.Role)+model;
        InspectOwner.ToolTip=InspectOwner.Text;
        DependencyText.Text="上游任务";DependencyText.Visibility=Visible(row.Dependencies.Length>0);
        var upstream=(task?.DependsOn??[]).Select(id=>
        {
            var dep=tasks.FirstOrDefault(t=>t.Id==id);
            return new Dependency(id,dep is null?id:id+" · "+dep.Owner+" · "+dep.State+" ›");
        }).ToList();
        if(DependencyLinks.ItemsSource is not List<Dependency> old || !old.SequenceEqual(upstream))DependencyLinks.ItemsSource=upstream;
        bool needsHelp=run.Attention && issueTask==row.Id;
        var prior=p.Activity?.Revisions.LastOrDefault(v=>v.TaskId==row.Id && v.Review is not null)?.Review;
        string? problem=row.OwnershipIssue??detail?.Blocker??(needsHelp?p.Display?.Problem??peer?.Detail??p.Display?.Headline:null);
        string? feedback=row.State!="已交付"?prior?.Feedback:null;
        BlockerTitle.Text=problem is not null?"待处理":feedback is not null?"返工反馈":"上次提问";
        BlockerText.Text=problem??feedback??detail?.PreviousBlocker;
        BlockerCard.Visibility=Visible(!string.IsNullOrWhiteSpace(BlockerText.Text));
        Resolution.Text=row.Label=="署名待核对"?"请在详细进度中核对任务号、原负责人和提交人。":
            problem is not null?p.Display?.Next:feedback is not null?"由原负责人在当前任务上修订。":"已经答复，等待原负责人续办。";
        BriefText.Text=planned?.Instruction??task?.Instruction;AcceptanceText.Text=task?.Acceptance;
        var receipts=timelines[row.Id];
        if(ReceiptList.ItemsSource is not List<TaskReceipt> previous || !previous.SequenceEqual(receipts))ReceiptList.ItemsSource=receipts;
        LastSeen.Text=receipts.FirstOrDefault()?.Time?.ToLocalTime().ToString("MM-dd HH:mm:ss")??"";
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
        LatestResult.Visibility=Visible(latest is not null);
        ResultHeading.Text=latest?.IsCurrent==false?"上一次交付":"交付摘要";
        ResultText.Text=latest?.Result;ResultText.ToolTip=latest?.Result;
        if(TaskFiles.ItemsSource is not OutputFile[] shown || !shown.SequenceEqual(latest?.Files??[]))
            TaskFiles.ItemsSource=latest?.Files??[];
    }

    private void TaskChanged(object sender,SelectionChangedEventArgs e)
    {
        if(workBinding || WorkRows.SelectedItem is not TaskLine row || currentRun is not {} run)return;
        inspected[(run.Origin,run.Id)]=row.Id;
        CompactPicker.SelectedValue=row.Id;
        ShowTask(row);
    }
    private void CompactChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!workBinding && CompactPicker.SelectedValue is string id && !Equals(WorkRows.SelectedValue,id))
            WorkRows.SelectedValue=id;
    }
    private void SelectTask(string? id)
    {
        if (id is null || currentRun is not {} run)return;
        Tabs.SelectedItem=TasksTab;
        WorkSearch.Clear();
        if(!WorkRows.Items.OfType<TaskLine>().Any(t=>t.Id==id))Unfinished.IsChecked=false;
        inspected[(run.Origin,run.Id)]=id;
        PopulateTasks(id);
        InspectorScroll.ScrollToTop();
        if (compact)CompactPicker.Focus();else WorkRows.Focus();
    }
    private void VisitDependency(object sender,RoutedEventArgs e)
    {
        if(sender is Button{Tag:string id}) SelectTask(id);
    }
    private void InspectOutput(object sender,RoutedEventArgs e)
    {
        OutputSearch.Clear();FilesOnly.IsChecked=false;ApplyOutputs();OutputsTab.IsSelected=true;
        if(WorkRows.SelectedItem is TaskLine row && OutputList.Items.OfType<DeliveredWork>().FirstOrDefault(o=>o.TaskId==row.Id) is {} deliverable)
        {
            OutputList.UpdateLayout();
            (OutputList.ItemContainerGenerator.ContainerFromItem(deliverable) as FrameworkElement)?.BringIntoView();
        }
    }
    private void VisitChat(object sender,RoutedEventArgs e)
    {
        if(chatUrl is null || !Uri.TryCreate(chatUrl,UriKind.Absolute,out var uri) || uri.Scheme!="codex")return;
        try{Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true})?.Dispose();}
        catch(Exception ex){ShowNotice(ex.Message);}
    }
    private void CopyChat(object sender,RoutedEventArgs e)
    {
        if(chatId is null)return;
        try{Clipboard.SetText(chatId);ShowNotice("已复制目标聊天编号。");}
        catch(Exception ex){ShowNotice(ex.Message);}
    }
    private void ShowNotice(string message){actionNotice=message;noticeExpires=Environment.TickCount64+7500;Notice.Text=message;Notice.ToolTip=message;}
    private void InspectSettings(object sender,RoutedEventArgs e)
    {
        if(WorkRows.SelectedItem is not TaskLine row) return;
        HostPicker.SelectedValue=row.Host;
        SettingsTab.IsSelected=true;
    }

    private void WindowResized(object sender,SizeChangedEventArgs e){if(IsLoaded)ResizeLayout();}
    private void LayoutBanner()=>RunBanner.Visibility=Visible(snapshot is not null && (ActualHeight>=740 || TasksTab.IsSelected));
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
        RouteGrid.Margin=new Thickness(narrow?7:18,gap,narrow?7:18,gap);
        RunSummary.Margin=new Thickness(0,gap,0,gap);
        SummaryCol.Width=new GridLength(width<930?1.25:1,GridUnitType.Star);
        RunSummary.Padding=new Thickness(narrow?11:20,0,narrow?9:17,0);
        Gauge.Visibility=Visible(width>=702);
        OriginCaption.Visibility=PeerCaption.Visibility=Visible(!shortScreen);
        NextText.Visibility=Visible(!shortScreen);
        Headline.FontSize=narrow?14:17;
        Tabs.Padding=new Thickness(0,shortScreen?6:13,0,0);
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
        if(e.Key==Key.K)
        {
            e.Handled=true;navHidden=false;ResizeLayout();RunSearch.Focus();RunSearch.SelectAll();
        }
        else if(e.Key==Key.B){e.Handled=true;ToggleNavigation(this,e);}
        else if(e.Key==Key.F)
        {
            e.Handled=true;
            if(TasksTab.IsSelected && compact){CompactPicker.IsDropDownOpen=true;return;}
            if(SettingsTab.IsSelected && ModelPicker.IsVisible && ModelPicker.IsEnabled){OpenModelPicker(this,e);return;}
            TextBox? box=TasksTab.IsSelected?WorkSearch:OutputsTab.IsSelected?OutputSearch:null;
            if(box is null)return;
            if(box==WorkSearch)WorkSearchBox.Visibility=Visibility.Visible;
            box.Focus();box.SelectAll();
        }
        else if(e.Key is >=Key.D1 and <=Key.D4 &&
            Tabs.Items.OfType<TabItem>().Where(i=>i.Visibility==Visibility.Visible).ElementAtOrDefault(e.Key-Key.D1) is {} tab)
        { e.Handled=true;tab.IsSelected=true; }
    }
    private void SearchChanged(object sender,TextChangedEventArgs e)
    {
        if(!IsLoaded)return;
        selectionVersion++;actionNotice=null;
        KeyHint.Visibility=Visible(RunSearch.Text.Length==0 && NavWidth.Width.Value>=225);
        ClearSearch.Visibility=Visible(RunSearch.Text.Length>0);
        searchDelay.Stop();searchDelay.Start();
    }
    private void ClearRunSearch(object sender,RoutedEventArgs e){RunSearch.Clear();RunSearch.Focus();}
    private async void FilterRuns(object sender,RoutedEventArgs e)
    {
        if(!IsLoaded)return;
        selectionVersion++;actionNotice=null;await RefreshAsync();
    }
    private void ResetFilter(object sender,RoutedEventArgs e){RunSearch.Clear();AllRuns.IsChecked=true;}
    private void ToggleTasks(object sender,RoutedEventArgs e)=>PopulateTasks();
    private void FindWork(object sender,TextChangedEventArgs e){if(IsLoaded && !binding)PopulateTasks();}
    private void FindOutput(object sender,TextChangedEventArgs e){if(IsLoaded && !binding)ApplyOutputs();}
    private void ClearWorkSearch(object sender,RoutedEventArgs e){WorkSearch.Clear();WorkSearch.Focus();}
    private void ClearOutputSearch(object sender,RoutedEventArgs e){OutputSearch.Clear();OutputSearch.Focus();}
    private void FilterOutputs(object sender,RoutedEventArgs e)=>ApplyOutputs();
    private void PeerSelected(object sender,RoutedEventArgs e)=>SelectTask(RunView.Focus(tasks.Where(t=>t.Host==peerHost))?.Id);
    private void FocusIssue(object sender,RoutedEventArgs e)
    {
        SelectTask(issueTask);
        if(BlockerCard.IsVisible)BlockerCard.BringIntoView();
    }
    private void ActionClicked(object sender,RoutedEventArgs e)
    {
        if (quickFile is not null){OpenChecked(quickFile);return;}
        if (currentRun?.Stage=="complete"){OutputSearch.Clear();FilesOnly.IsChecked=false;ApplyOutputs();OutputsTab.IsSelected=true;return;}
        FocusIssue(sender,e);
    }
    private void OpenFolder(object sender,RoutedEventArgs e)
    {
        try
        {
            if(workspacePath is not {} path || !Path.IsPathFullyQualified(path) || new Uri(path).IsUnc || !Directory.Exists(path))
            {ShowNotice("本地工程目录已移动或无法访问。");return;}
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();
        }
        catch(Exception ex){ShowNotice(ex.Message);}
    }
    private void CopyResult(object sender,RoutedEventArgs e)
    {
        if (sender is not Button{Tag:string text})return;
        try{Clipboard.SetText(text);ShowNotice("已复制交付内容。");}catch(Exception ex){ShowNotice(ex.Message);}
    }
    private void CopyStatus(object sender,RoutedEventArgs e)
    {
        if (currentRun is not {} run || snapshot is null)return;
        try
        {
            var lines=new List<string>{run.Project+"   ·   "+Headline.Text,"Bifrost "+run.Id,run.Route};
            foreach(var row in tasks)
            {
                var receipt=timelines[row.Id].FirstOrDefault();
                lines.Add(row.Id+"  "+row.Owner+"  "+row.Label+"   "+Clock(receipt?.Time)+"  "+receipt?.Text);
            }
            Clipboard.SetText(string.Join(Environment.NewLine,lines));
            ShowNotice("已复制运行编号、负责人和最近动作。");
        }
        catch(Exception ex){ShowNotice(ex.Message);}
    }
    private async void WorkspaceOpened(object sender,EventArgs e){scopeOptionsDirty=true;await RefreshAsync();}
    private async void WorkspaceChanged(object sender,SelectionChangedEventArgs e)
    {
        if(binding || !IsLoaded || WorkspacePicker.SelectedItem is not FolderOption item || string.Equals(item.Path,scope,StringComparison.OrdinalIgnoreCase))return;
        scope=item.Path;selectionVersion++;await RefreshAsync();
    }
    private async void ManualRefresh(object sender,RoutedEventArgs e){actionNotice=null;scopeOptionsDirty=true;await RefreshAsync();}
    private void ChooseWorkspace(object sender,RoutedEventArgs e)
    {var d=new OpenFolderDialog{Title="选择工程目录"};if(d.ShowDialog(this)==true)ChangeScope(panel,d.FolderName);}
    private void ChooseData(object sender,RoutedEventArgs e)
    {var d=new OpenFolderDialog{Title="选择包含 Bifrost 任务板的数据目录"};if(d.ShowDialog(this)==true)ChangeScope(new(d.FolderName),null);}
    private async void ChangeScope(ProjectPanel next,string? folder)
    {panel=next;scope=folder;scopeOptionsDirty=true;settingsBound=false;actionNotice=null;selectionVersion++;await RefreshAsync();}
    private void OpenArtifact(object sender,RoutedEventArgs e)
    {
        if(sender is Button{Tag:OutputFile file})OpenChecked(file);
    }
    private async void OpenChecked(OutputFile file)
    {
        if(!file.CanOpen)return;
        try
        {
            if(!File.Exists(file.Path)){ShowNotice("此交付文件已移动。"+file.Path);return;}
            if(!await file.MatchesReceiptAsync()){ShowNotice("当前磁盘文件与这次回执的 SHA-256 不一致。可用“定位文件”核对版本。");return;}
            Process.Start(new ProcessStartInfo(file.Path){UseShellExecute=true})?.Dispose();
        }
        catch(Exception ex){ShowNotice(ex.Message);}
    }

    private async void OpenDetails(object sender,RoutedEventArgs e)
    {
        if (currentRun is not {} run) return;
        try
        {
            var source=panel;
            string path=await Task.Run(()=>source.Details(run));
            Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();
        }
        catch (Exception ex) {ShowNotice("打开进度页失败。"+ex.Message);}
    }
    private void LocateArtifact(object sender,RoutedEventArgs e)
    {
        if (sender is not Button{Tag:string path}) return;
        try
        {
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) {ShowNotice("文件已移动或当前无法访问。"+path);return;}
            var start=new ProcessStartInfo("explorer.exe") {UseShellExecute=false,Arguments="/select,\""+Path.GetFullPath(path)+"\""};
            Process.Start(start)?.Dispose();
        }
        catch (Exception ex) {ShowNotice(ex.Message);}
    }
}
