using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HarnessBridge.Panel;

namespace HarnessBridge.Checks;

internal static class PanelCheck
{
    private static void Check(bool ok,string reason) { if (!ok) throw new InvalidOperationException(reason); }
    private static void CheckTaskSelection(DispatchCatalog catalog)
    {
        WorkStatus Row(string id,string owner,string state,params string[] dependencies) =>
            new(new(id,owner,"work","pass",dependencies),"lead",state,null);
        var pi=new ChatDelivery("writer",null,"queued",0,null,Host:"pi"){Pi=new("offline","old")};
        var ready=Row("ready","writer","queued","done") with {Timing=new(new(2,null),null,null)};
        var running=Row("active","writer","running");
        var progress=new PlanProgress("priority",1,"fixture","running",true,[pi],Tasks:[
            Row("await","writer","queued","missing"),ready,Row("done","lead","done"),running,
            Row("later","writer","queued","active","done"),Row("free","writer","queued"),Row("other","reader","queued")
        ]);
        var display=catalog.DescribeProgress(progress);
        Check(display.Stage=="offline" && display.Headline.StartsWith("active · Pi "),"stale queue took precedence over a claim");
        var waiting=new ChatDelivery("reader",null,"queued",0,null,Host:"codex");
        display=catalog.DescribeProgress(progress with {Deliveries=[pi,waiting]});
        Check(display.Stage=="queued" && display.Headline.Contains("reader"),"one claim hid a different owner's queued wake");
        var settled=progress with {Tasks=[ready],Deliveries=[pi with {State="awaiting_join"}]};
        display=catalog.DescribeProgress(settled);
        Check(display.Stage=="offline" && display.Headline.StartsWith("ready · Pi "),"ready Pi task lost route status");
        Check(catalog.DescribeProgress(progress with {Deliveries=[]}).Headline.Contains("active"),
            "a ready row outranked an already running task");
    }

    internal static async Task<int> VerifyAsync(string root)
    {
        string folder=Directory.CreateDirectory(Path.Combine(root,"project")).FullName;
        string other=Directory.CreateDirectory(Path.Combine(root,"other")).FullName;
        var panel=new ProjectPanel(root);
        Check(panel.Runs().Count==0 && panel.Settings(folder)==InferenceSettings.Inherit,"empty panel");
        var pref=new InferenceSettings("fixture-selected","high");
        panel.Save(folder,pref);
        Check(panel.Settings(other)==InferenceSettings.Inherit,"settings leaked to another workspace");
        var catalog=new DispatchCatalog(root,origin:"antigravity");
        CheckTaskSelection(catalog);
        var draft=catalog.SaveDraft("panel-codex","lead","sample","sample",[new("C1","worker","run","pass")],
            [new("worker",Dedicated:true,Host:"codex")],null,null,folder);
        Check(draft.Content.Model==pref.Model && draft.Content.ReasoningEffort==pref.Effort,"draft defaults");
        var row=panel.Runs(folder).Single();
        panel.Save(folder,new("fixture-model","medium"),row);
        Check(catalog.ReadDraft(row.Id).Revision==row.Revision+1,"draft revision");
        try {panel.Save(folder,InferenceSettings.Inherit,row);throw new Exception("stale write accepted");}
        catch(InvalidOperationException) { }
        Check(panel.Settings(folder).Effort=="medium","partial defaults commit on revision conflict");
        catalog.Approve(row.Id,row.Revision+1);
        panel.Save(folder,InferenceSettings.Inherit);
        Check(catalog.ReadDraft(row.Id).Content.Model=="fixture-model","confirmed snapshot mutated");

        var source=new DispatchCatalog(root);
        PlanProposal Queue(string name)
        {
            var added=source.SaveDraft(name,"lead","sample","sample",[new("T1","grok","sum","checked")],
                [new("grok",Host:"grok-build")],null,null,folder);
            source.PublishApproved(source.Approve(added.DraftId,added.Revision));
            return added;
        }
        var first=Queue("grok-first");
        Check(panel.Workspaces().Count==1 && panel.Workspaces()[0]==folder,"workspace picker has duplicate or missing runs");
        string samplePath=Path.Combine(folder,"report.txt");
        File.WriteAllText(samplePath,"original");
        string digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(samplePath)));
        var savedFile=new OutputFile(samplePath,digest);
        Check(savedFile.CanOpen && await savedFile.MatchesReceiptAsync(),"verified artifact not openable");
        File.WriteAllText(samplePath,"replacement");
        Check(!await savedFile.MatchesReceiptAsync() && !new OutputFile(Path.Combine(folder,"task.cmd"),digest).CanOpen,"wrong artifact version opened");
        var until=TimeSpan.Zero;
        JsonElement Stop(string chat,string generation,string status="completed")=>JsonSerializer.SerializeToElement(
            new {conversation_id=chat,generation_id=generation,workspace_roots=new[]{folder},hook_event_name="stop",status});
        Task<string?> Hook(JsonElement data)=>GrokDesktopHook.HandleAsync(data,folder,root,"test_bridge","grok",until,CancellationToken.None);
        Check(await Hook(Stop("A","0")) is null,"unregistered chat received a task");
        await using var grok=new ProjectCoordinator(new("grok-build","default",root,null));
        var offer=await new PlanDispatch(new("grok-build","default",root,null),grok).ListenAsync(folder,"grok",0,CancellationToken.None);
        Check(offer.DraftId==first.DraftId,"first join");
        var payload=JsonSerializer.Serialize(new {content=new[]{new {type="text",text=JsonSerializer.Serialize(offer,new JsonSerializerOptions(JsonSerializerDefaults.Web))}}});
        await Hook(JsonSerializer.SerializeToElement(new {conversation_id="A",generation_id="1",workspace_roots=new[]{folder},
            hook_event_name="afterMCPExecution",mcp_server_name="test_bridge",tool_name="work_listen",result_json=payload}));
        async Task Register(string server,string chat) =>
            await GrokDesktopHook.HandleAsync(JsonSerializer.SerializeToElement(new {conversation_id=chat,workspace_roots=new[]{folder},
                hook_event_name="afterMCPExecution",mcp_server_name=server,tool_name="project_join",
                result_json=new {structuredContent=new {agent="grok",project=first.RunProject}}}),
                folder,root,server,"grok",until,CancellationToken.None);
        await Register("same","A");
        await Register("alternate","B");
        string member=offer.Participant!.Member;
        await grok.NextAsync(member,null,0,CancellationToken.None);
        await grok.FinishAsync(member,"T1","first result",CancellationToken.None);
        var completed=panel.Status(panel.Runs(folder).Single(r=>r.Id==first.DraftId));
        Check(completed.Display?.Stage=="complete" && completed.OriginalHandoff!.AllSubmittedByOwners,"finished MCP-only board read as offline");
        Check(await Hook(Stop("A","1")) is null,"finished ticket reoffered");
        using(var cancel=new CancellationTokenSource())
        {
            var parked=GrokDesktopHook.HandleAsync(Stop("A","parked"),folder,root,"test_bridge","grok",TimeSpan.FromMinutes(1),cancel.Token);
            var route=(TargetChoice)PlanDispatch.ReadWorkspace(root,"targets",folder,"grok","grok-build");
            Check(route.GrokDesktop is {State:"desktop_standby",StandbyChat:"A",CanStartIdleChat:false},"real stop wait not advertised");
            var twin=GrokDesktopHook.HandleAsync(Stop("A","same-turn"),folder,root,"same","grok",TimeSpan.FromMinutes(1),cancel.Token);
            Check(GrokDesktopHook.Active(root,folder).GetValueOrDefault("grok")=="A","two servers in the same chat became ambiguous");
            using var second=new CancellationTokenSource();
            var alternate=GrokDesktopHook.HandleAsync(Stop("B","other-turn"),folder,root,"alternate","grok",TimeSpan.FromMinutes(1),second.Token);
            Check(!GrokDesktopHook.Active(root,folder).ContainsKey("grok"),"different standby chats elected an arbitrary receiver");
            second.Cancel();
            try{await alternate;}catch(OperationCanceledException){}
            Check(GrokDesktopHook.Active(root,folder).GetValueOrDefault("grok")=="A","unrelated cancellation removed live chat");
            cancel.Cancel();
            try{await twin;}catch(OperationCanceledException){}
            try{await parked;}catch(OperationCanceledException){}
            route=(TargetChoice)PlanDispatch.ReadWorkspace(root,"targets",folder,"grok","grok-build");
            Check(route.GrokDesktop?.State=="desktop_turn_required","closed hook still advertised as a live chat");
        }
        var listener=new PlanDispatch(new("grok-build","default",root,null),grok);
        var clock=System.Diagnostics.Stopwatch.StartNew();
        Check((await listener.ListenAsync(folder,"grok",1,CancellationToken.None)).State=="timeout" &&
            clock.ElapsedMilliseconds>=900,"empty work_listen returned early");
        using (var canceled=new CancellationTokenSource())
        {
            var call=listener.ListenAsync(folder,"grok",45,canceled.Token);
            canceled.Cancel();
            try { await call; throw new Exception("work_listen ignored cancellation"); }
            catch(OperationCanceledException) { }
        }
        Console.WriteLine("PASS simultaneous standby chats, independent cancellation and listener timeouts.");
        var gated=source.SaveDraft("grok-deps","lead","sample","sample",
            [new("a","lead","collect","ok"),new("b","lead","verify","ok"),new("g","grok","sum","ok",["a","b"])],
            [new("grok",Host:"grok-build")],null,null,folder);
        source.PublishApproved(source.Approve(gated.DraftId,1));
        var board=new ProjectStore(Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(gated.RunProject)));
        board.Join("lead","codex",new(12341,"lead","test"));
        board.Next("lead",null);
        board.Finish("lead","a","one");
        Check(await Hook(Stop("A","early")) is null,"partially complete dependencies triggered an offer");
        board.Next("lead",null);
        board.Finish("lead","b","two");
        Check((await Hook(Stop("A","unlocked")))?.Contains(gated.RunProject)==true,"ready dependencies did not release original ticket");
        board.Join("grok","grok-build",new(12342,"grok","test"));
        board.Next("grok",null);
        board.Finish("grok","g","done");
        source.Reconcile();
        var next=Queue("grok-second");
        var waiting=panel.Status(panel.Runs(folder).Single(r=>r.Id==next.DraftId));
        Check(waiting.Display?.Stage=="desktop_turn_required" && waiting.Chat.Work.Single().State=="待领取","cold desktop advertised as automatically dispatchable");
        Check(await Hook(Stop("other","1")) is null && await Hook(Stop("A","2","aborted")) is null,"wrong chat or cancelled turn received a task");
        string? wake=await Hook(Stop("A","3"));
        Check(panel.Status(panel.Runs(folder).Single(r=>r.Id==next.DraftId)).Deliveries.Single().GrokDesktop is {Stage:"offered",Chat:"A"},"warm desktop receipt disappeared after stop returned");
        Check(wake?.Contains(next.RunProject)==true && await Hook(Stop("A","3"))==wake && await Hook(Stop("A","4")) is null,"native follow-up identity/dedup");
        Check(panel.Status(panel.Runs(folder).Single(r=>r.Id==next.DraftId)).Tasks!.Single().State=="queued","hook claimed work for Grok");
        string cfg=Directory.CreateDirectory(Path.Combine(folder,".cursor")).FullName;
        string config=Path.Combine(cfg,"mcp.json");
        object Entry(params string?[] args)=>new {args};
        var match=Entry("--data",root,"--side","grok-build","--data",other);
        File.WriteAllText(config,JsonSerializer.Serialize(new {mcpServers=new {first=match,second=match}}));
        try { GrokHookInstall.ProjectServer(folder,root); throw new Exception("accepted two matching Grok servers"); }
        catch (InvalidOperationException e) when (e.Message.Contains("--side grok-build")) { }
        var servers=new {test_bridge=match,other=Entry("--side","grok-build","--data",other),
            duplicate=Entry("--side","pi","--side","grok-build","--data",root),partial=Entry("--side"),empty=new {args="invalid"}};
        File.WriteAllText(config,"// local servers\n{\"mcpServers\":"+JsonSerializer.Serialize(servers)+",}");
        Check(GrokHookInstall.ProjectServer(folder,root)=="test_bridge","Grok config ignored flag ordering, folder or first occurrence");
        File.WriteAllText(Path.Combine(cfg,"hooks.json"),"""{"version":1,"hooks":{"stop":[{"command":"existing-hook"}]}}""");
        GrokHookInstall.Install(folder,root,Environment.ProcessPath!,"grok");
        string before=File.ReadAllText(Path.Combine(cfg,"hooks.json"));
        GrokHookInstall.Install(folder,root,Environment.ProcessPath!,"grok");
        var handlers=JsonDocument.Parse(before).RootElement.GetProperty("hooks");
        Check(handlers.GetProperty("stop").GetArrayLength()==2 && handlers.GetProperty("afterMCPExecution").GetArrayLength()==1 &&
            before.Contains("existing-hook") && before==File.ReadAllText(Path.Combine(cfg,"hooks.json")),"project hook merge/idempotency");
        Check(handlers.TryGetProperty("sessionStart",out _) && handlers.TryGetProperty("workspaceOpen",out _),"missing desktop lifecycle hooks");
        GrokDesktopIntake.Prepare(root,"codex",next.DraftId,"grok");
        GrokDesktopIntake.Prepare(root,"codex",next.DraftId,"grok");
        JsonElement Start(string chat,bool background=false,string? where=null)=>JsonSerializer.SerializeToElement(new
            {hook_event_name="sessionStart",session_id=chat,is_background_agent=background,composer_mode="agent",workspace_roots=new[]{where??folder}});
        var pendingRun=panel.Runs(folder).Single(r=>r.Id==next.DraftId);
        Check(panel.Status(pendingRun).Deliveries.Single().GrokDesktop?.Stage=="prepared","arm incorrectly recorded delivery");
        await Hook(JsonSerializer.SerializeToElement(new{hook_event_name="workspaceOpen",workspace_roots=new[]{folder}}));
        Check(panel.Status(pendingRun).Deliveries.Single().GrokDesktop?.Stage=="workspace","no workspace receipt");
        Check(await Hook(Start("cloud",true)) is null && await Hook(Start("wrong",where:other)) is null,"wrong workspace or background chat bound a ticket");
        Check((await Hook(Start("desktop-B")))?.Contains(next.RunProject)==true && await Hook(Start("desktop-C")) is null,"wrong new desktop chat");
        Check(await Hook(Stop("desktop-B","first","aborted")) is null,"cancelled turn received a prompt");
        var follow=await Hook(Stop("desktop-B","first"));
        Check(follow?.Contains(next.RunProject)==true && await Hook(Stop("desktop-B","first"))==follow && await Hook(Stop("desktop-B","second")) is null,"duplicate or lost desktop dispatch");
        var proof=panel.Status(pendingRun);
        Check(proof.Tasks!.Single().State=="queued" && proof.Deliveries.Single().GrokDesktop is {Stage:"offered",Chat:"desktop-B"},"desktop callback was counted as work");
        await Hook(JsonSerializer.SerializeToElement(new{hook_event_name="sessionEnd",session_id="desktop-B",workspace_roots=new[]{folder}}));
        GrokDesktopIntake.Prepare(root,"codex",next.DraftId,"grok");
        Check((await Hook(Start("desktop-C")))?.Contains(next.RunProject)==true,"closed desktop chat could not be replaced for its pending ticket");
        GrokDesktopObservation? Desktop()=>panel.Status(pendingRun).Deliveries.Single().GrokDesktop;
        JsonElement Join(string id,string project,bool isError=false)=>JsonSerializer.SerializeToElement(new {
            hook_event_name="afterMCPExecution",conversation_id=id,workspace_roots=new[]{folder},
            mcp_server_name="test_bridge",tool_name="project_join",result_json=new {
                isError,structuredContent=new {agent="grok",project}
            }
        });
        await Hook(JsonSerializer.SerializeToElement(new {hook_event_name="sessionEnd",session_id="other",workspace_roots=new[]{folder}}));
        await Hook(JsonSerializer.SerializeToElement(new {hook_event_name="workspaceOpen",workspace_roots=new[]{folder}}));
        await Hook(Join("desktop-C",first.RunProject));
        await Hook(Join("desktop-C",next.RunProject,true));
        Check(Desktop() is {Stage:"session",Chat:"desktop-C"},"unrelated or failed hook consumed the current session");
        Check((await Hook(Start("desktop-C")))?.Contains(next.RunProject)==true,"retry lost the original prompt");
        await Hook(Join("desktop-C",next.RunProject));
        var joined=Desktop();
        await Hook(Join("desktop-C",next.RunProject));
        Check(joined is {Stage:"joined",Chat:"desktop-C"} && Desktop()==joined && await Hook(Start("desktop-C")) is null,
            "project_join receipt was not idempotent or replayed an invitation");
        Check(panel.Status(pendingRun).Tasks!.Single().State=="queued","observing a join claimed a task");
        Console.WriteLine("PASS panel: workspace settings, revision conflict, approval, board stages, real work receipts, scoped desktop lifecycle and idempotent hook dispatch.");
        return 0;
    }

    internal static int Browse(string output,string board,string runId)
    {
        var test=new PanelScreen(output,board);
        var runs=test.Control<ListBox>("RunList");
        var window=test.Window;
        try
        {
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            window.Show();
            test.Wait(()=>runs.Items.Count>0);
            long ms=elapsed.ElapsedMilliseconds;
            var items=runs.Items.OfType<PanelRun>().ToList();
            test.Capture("all.png");
            var target=items.Single(i=>i.Id==runId);
            runs.SelectedItem=target;
            test.Wait(()=>test.Text("TitleText")==target.Project && test.Control<ListBox>("WorkRows").Items.Count>0);
            var search=test.Control<TextBox>("RunSearch");
            search.Text=runId[..12];
            test.Wait(()=>runs.Items.Count==1 && ((PanelRun)runs.SelectedItem).Id==runId);
            search.Clear();
            test.Wait(()=>runs.Items.Count==items.Count);
            Check(((PanelRun)runs.SelectedItem).Id==runId,"search reset lost selected run");
            test.Capture("selected.png");
            var big=items.OrderByDescending(r=>int.TryParse(r.Progress.Split('/').Last(),out var count)?count:0).First();
            if (int.TryParse(big.Progress.Split('/').Last(),out var total) && total>=5)
            {
                runs.SelectedItem=big;
                var work=test.Control<ListBox>("WorkRows");
                test.Wait(()=>work.Items.Count==total && test.Text("TitleText")==big.Project);
                var field=test.Control<TextBox>("WorkSearch");
                Check(field.IsVisible,"large board lacks task search");
                string id=work.Items.OfType<TaskLine>().Last().Id;
                field.Text=id;
                Check(work.Items.Count<total && work.Items.OfType<TaskLine>().Any(w=>w.Id==id),"large board task filtering");
                test.Capture("many.png");
                field.Clear();
            }
            Console.WriteLine($"PASS read-only panel: {ms} ms to first list, {items.Count} runs, {items.Count(r=>r.Issue!=null)} read errors, {items.Count(r=>r.Attention)} attention. {output}");
            return 0;
        }
        finally {window.Close();}
    }

    internal static int View(string output,string board,string workspace,string runId)
    {
        var panel=new ProjectPanel(board);
        var run=panel.Runs(workspace).Single(r=>r.Id==runId);
        var status=panel.Status(run);
        var test=new PanelScreen(output,board,workspace);
        var window=test.Window;
        T Control<T>(string name) where T:class=>test.Control<T>(name);
        void Wait(Func<bool> condition)=>test.Wait(condition);
        void Capture(string name)=>test.Capture(name);
        try
        {
            window.Show();
            double normalWidth=window.Width;
            var runs=Control<ListBox>("RunList");
            Wait(()=>runs.Items.OfType<PanelRun>().Any(r=>r.Id==run.Id));
            runs.SelectedItem=runs.Items.OfType<PanelRun>().Single(r=>r.Id==run.Id);
            var table=Control<ListBox>("WorkRows");
            Wait(()=>Control<TextBlock>("TitleText").Text==run.Project && table.Items.Count==status.Tasks?.Count && table.SelectedItem is TaskLine);
            var firstTask=(TaskLine)table.SelectedItem;
            Check(Control<TextBlock>("InspectTitle").Text==firstTask.Title,"inspector not bound to selected work");
            if(firstTask.Host=="grok-build" && firstTask.State=="待领取")
            {
                Check(Control<TextBlock>("Headline").Text.Contains(firstTask.Id) && Control<TextBlock>("Headline").Text.Contains("Grok"),"actionable status missing");
                if (status.Deliveries.FirstOrDefault(d=>d.Agent==firstTask.Role)?.GrokDesktop is {Stage:"prepared"})
                    Check(Control<TextBlock>("NextText").Text.Contains("Grok") && Control<TextBlock>("SentLabel").Text!="已领取",
                        "desktop request was hidden or misreported as a claim");
            }
            Capture("progress.png");
            var dependent=table.Items.OfType<TaskLine>().FirstOrDefault(row=>row.Dependencies.Length>0);
            if(dependent is not null)
            {
                table.SelectedValue=dependent.Id;
                var links=Control<ItemsControl>("DependencyLinks");
                Check(links.Items.Count>0 && Control<TextBlock>("DependencyText").Visibility==Visibility.Visible,"missing dependency");
                window.Width=850;Wait(()=>Grid.GetRow(Control<Border>("Inspector"))==1);
                Check(Equals(table.SelectedValue,dependent.Id),"resize lost the selected work");
                Capture("dependency.png");
                links.UpdateLayout();
                var parent=links.ItemContainerGenerator.ContainerFromIndex(0) as DependencyObject;
                static Button? FindButton(DependencyObject node)
                {
                    if(node is Button b)return b;
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                        if(FindButton(VisualTreeHelper.GetChild(node,i)) is {} found)return found;
                    return null;
                }
                var go=FindButton(parent!)??throw new InvalidOperationException("upstream task link unavailable");
                go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(Equals(table.SelectedValue,go.Tag),"upstream link opened a different task");
                window.Width=normalWidth;
                Wait(()=>Grid.GetRow(Control<Border>("Inspector"))==0);
            }
            Control<TabItem>("OutputsTab").IsSelected=true;
            int outputs=Control<ItemsControl>("OutputList").Items.Count;
            if(status.OriginalHandoff?.AllSubmittedByOwners==true) Check(outputs>0,"finished run missing actual owner delivery");
            if(status.Tasks?.All(t=>t.State!="done")==true && status.Activity?.Revisions.Count==0)
                Check(outputs==0 && Control<TextBlock>("OutputMessage").Text.Contains("尚无交付"),"pending task displayed output");
            Capture("deliveries.png");
            if (status.Activity?.Questions is {Count:>0} questions)
            {
                var tab=Control<TabItem>("QuestionsTab");
                Check(tab.Visibility==Visibility.Visible && Control<ItemsControl>("Conversations").Items.Count==questions.Count,
                    "conversation history lost");
                tab.IsSelected=true;
                Capture("questions.png");
            }
            Control<TabItem>("SettingsTab").IsSelected=true;
            var host=Control<ListBox>("HostPicker");
            string defaultHost=(string)host.SelectedValue;
            if(status.Deliveries.Select(d=>d.Host).Distinct().Count()==1)
                Check(defaultHost==status.Deliveries[0].Host,"default settings belong to another host");
            if(defaultHost is not ("codex" or "pi")) Check(Control<Grid>("CodexSettings").Visibility==Visibility.Collapsed &&
                Control<StackPanel>("DesktopSettings").Visibility==Visibility.Visible && !Control<Button>("SaveButton").IsEnabled,"foreign model controls visible");
            Capture("host.png");
            if (defaultHost=="pi")
            {
                var reported=status.Deliveries.Single(d=>d.Host=="pi").ReportedModel;
                var list=Control<ListBox>("Models");
                var native=list.Items.OfType<CodexModelChoice>().Where(m=>m.Model.Length>0).ToList();
                Check(native.Count>0 && native.Count==panel.PiModels(workspace).Count,"Pi registry did not reach panel");
                Check(native.All(m=>PiModel.ReceiptId(m.Model)==m.Model),"Pi receipt rewrites available model IDs");
                Check(PiModel.ReceiptId("a/b\nc")=="" && PiModel.ReceiptId("a/"+new string('x',199))=="",
                    "invalid IDs must not be silently rewritten");
                var exact=native.FirstOrDefault(m=>m.Model==reported);
                bool legacy=exact is null && reported is not null && status.Model is {} planned &&
                    planned.Contains('~') && planned.Replace("~","")==reported;
                var model=exact ?? (legacy?native.First(m=>m.Model==status.Model):
                    throw new InvalidOperationException("Pi reported a model outside the current catalog"));
                var search=Control<TextBox>("ModelSearch");
                var picker=Control<Button>("ModelPicker");
                var menu=Control<System.Windows.Controls.Primitives.Popup>("ModelMenu");
                var prior=panel.PiSettings(workspace);
                var beforePick=Control<TextBlock>("ChosenModel").Text;
                Wait(()=>picker.IsVisible && picker.IsEnabled);
                Check(picker.ActualWidth>300,"Pi model selector is hidden or too narrow");
                if(prior==InferenceSettings.Inherit)
                    Check(list.SelectedIndex==-1 && Control<ListBox>("Efforts").Items.Count==0 &&
                        !Control<Button>("SaveButton").IsEnabled,
                        $"Pi initial selection index {list.SelectedIndex}, levels {Control<ListBox>("Efforts").Items.Count}, save {Control<Button>("SaveButton").IsEnabled}");
                picker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(()=>menu.IsOpen && search.IsVisible && list.IsVisible);
                search.Text="__no-such-model__";
                Check(list.Items.Count==0 && Control<TextBlock>("NoModels").Visibility==Visibility.Visible,"empty model results");
                search.Text=model.Model;
                list.SelectedItem=model;
                menu.IsOpen=false;
                Wait(()=>search.Text.Length==0);
                Check(panel.PiSettings(workspace)==prior && Control<TextBlock>("ChosenModel").Text==beforePick,
                    "browsing or dismissing the picker changed the Pi model");
                var use=Control<Button>("CopyReported");
                if(legacy)
                {
                    var receipt=Control<TextBlock>("NativeDepth").Text;
                    Check(receipt.Contains(reported!) && receipt.Contains(model.Model) && use.Visibility==Visibility.Collapsed,
                        "legacy Pi receipt was rewritten or offered as an exact model");
                    Check(beforePick==(prior.Model??"请选择模型"),"legacy receipt displaced project preference");
                    Capture("pi-legacy-receipt.png");
                    Console.WriteLine($"PASS Pi panel · {native.Count} IDs intact · preserved raw and planned values · {output}");
                    return 0;
                }
                Check(use.Visibility==Visibility.Visible,"no settings recall");
                use.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(Equals(list.SelectedItem,model),"failed to restore reported model");
                search.Text=reported!.Split('/').Last();
                Check(list.Items.Contains(model) && list.Items.OfType<CodexModelChoice>().All(m=>(m.Id+" "+m.Name+" "+m.Model).Contains(search.Text,StringComparison.OrdinalIgnoreCase)),"model search");
                var depths=Control<ListBox>("Efforts");
                Check(depths.Items.Count==model.Efforts.Length+1,"Pi levels belong to another model");
                Check(Control<Button>("SaveButton").IsEnabled && Control<CheckBox>("ApplyDraft").Visibility==Visibility.Collapsed,
                    "Pi controls could revise the wrong host draft");
                Check(Control<TextBlock>("NativeDepth").Text.Contains(reported!),"Pi model receipt missing");
                Check(depths.SelectedIndex==1+Array.IndexOf(model.Efforts,status.Deliveries.Single(d=>d.Host=="pi").ReportedEffort),"failed to restore reported effort");
                Capture("pi-settings.png");
                Console.WriteLine($"PASS Pi panel · {native.Count} models · {reported} [{string.Join(", ",model.Efforts)}] · {outputs} deliveries · {output}");
                return 0;
            }
            host.SelectedValue="codex";
            Wait(()=>Control<Button>("SaveButton").IsEnabled);
            var models=Control<ListBox>("Models");
            var actual=models.Items.OfType<CodexModelChoice>().Where(m=>m.Model.Length>0).ToList();
            Check(actual.Count>0,"native model list empty");
            var sample=actual.FirstOrDefault(m=>m.IsDefault && m.Efforts.Length>0)??actual.First(m=>m.Efforts.Length>0);
            models.SelectedItem=sample;
            Check(Control<ListBox>("Efforts").Items.Count==sample.Efforts.Length+1,"available native effort selection");
            Control<ListBox>("Efforts").SelectedIndex=1+Array.IndexOf(sample.Efforts,sample.Efforts.Contains("medium")?"medium":sample.Efforts[0]);
            Capture("settings.png");
            File.WriteAllText(Path.Combine(output,"panel.json"),JsonSerializer.Serialize(new {run.Project,run.Id,status.Display!.Stage,
                work=status.Chat.Work,owners=status.OriginalHandoff,desktop=status.Deliveries.Select(d=>new {d.Agent,d.Host,d.GrokDesktop}),
                defaultHost,visibleDeliveries=outputs,nativeCodexModels=actual.Count,exampleModel=sample.Model,efforts=sample.Efforts},new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine($"PASS live panel {run.Project}: {status.Display.Stage}, {actual.Count} native models, {sample.Model} [{string.Join(", ",sample.Efforts)}]. {output}");
        }
        finally {window.Close();}
        return 0;
    }
}
