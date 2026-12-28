using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using HarnessBridge.Panel;

namespace HarnessBridge.Checks;

// A changing SQLite project and the real WPF polling loop. Model requests use the local protocol fixture.
internal static class PanelScenarioCheck
{
    private static void Check(bool value,string reason)
    {
        if(!value)throw new InvalidOperationException(reason);
    }

    private static void CheckModelSwitch(PanelScreen screen,string root,string folder)
    {
        var hosts=screen.Control<ListBox>("HostPicker");
        var models=screen.Control<ListBox>("Models");
        var save=screen.Control<Button>("SaveButton");
        string? cli=Environment.GetEnvironmentVariable("HARNESSBRIDGE_CODEX_CLI");
        string? fixture=Environment.GetEnvironmentVariable("HB_TEST_CODEX");
        string pause=Path.Combine(root,"pause-models");
        File.WriteAllText(Path.Combine(root,"fixture.json"),System.Text.Json.JsonSerializer.Serialize(new {
            folder,chat=Guid.NewGuid().ToString(),dedicated=Guid.NewGuid().ToString()}));
        File.WriteAllText(pause,"");
        try
        {
            Environment.SetEnvironmentVariable("HARNESSBRIDGE_CODEX_CLI",Environment.ProcessPath);
            Environment.SetEnvironmentVariable("HB_TEST_CODEX",root);
            hosts.SelectedValue="codex";
            screen.Wait(()=>File.Exists(Path.Combine(root,"reading-models")));
            Check(!save.IsEnabled,"save enabled before the host returned a model list");
            hosts.SelectedValue="pi";
            File.Delete(pause);
            Check(models.Items.OfType<CodexModelChoice>().Any(m=>m.Model=="local/strong") && !save.IsEnabled,
                "switching during a Codex read lost the Pi catalog");
            hosts.SelectedValue="codex";
            screen.Wait(()=>save.IsEnabled && models.Items.OfType<CodexModelChoice>().Any(m=>m.Model=="fixture-model"));
            Check(!models.Items.OfType<CodexModelChoice>().Any(m=>m.Model.StartsWith("local/")),"Pi choices leaked into Codex");
            hosts.SelectedValue="pi";
            Check(models.SelectedIndex==-1 && !save.IsEnabled && models.Items.Count==3,
                "stale selection followed the model read back into Pi");
        }
        finally
        {
            File.Delete(pause);
            Environment.SetEnvironmentVariable("HARNESSBRIDGE_CODEX_CLI",cli);
            Environment.SetEnvironmentVariable("HB_TEST_CODEX",fixture);
        }
    }

    internal static int Run(string root)
    {
        string folder=Directory.CreateDirectory(Path.Combine(root,"Prism")).FullName;
        string docs=Directory.CreateDirectory(Path.Combine(root,"Docs")).FullName;
        string chat=Guid.NewGuid().ToString("D");
        var db=new DispatchCatalog(root,origin:"antigravity");
        var other=new DispatchCatalog(root);
        var mock=new ChatTarget("builder",chat,Host:"codex");
        var candidates=new List<WorkspaceChat>{new(chat,DateTimeOffset.UtcNow)};
        var draft=other.SaveDraft("文档站 · 全文检索","lead","设计检索","隔离测试",
            [new("T1","pi","构建增量索引","覆盖中文分词")],[new("pi",Host:"pi")],null,null,docs);
        var settings=new ProjectPanel(root);
        var pi=new PiSessions(root);
        pi.RememberModels(new(docs,PiSessions.DedicatedId(root,docs,"pi"),Guid.NewGuid()),
            [new("local/fast",["low"]),new("local/strong",["medium","high"])]);
        var pending=other.SaveDraft("工时周报","lead","核对工时","隔离测试",
            [new("T1","grok","核对本周工时","产出报告")],[new("grok",Host:"grok-build")],null,null,docs);
        other.PublishApproved(other.Approve(pending.DraftId,pending.Revision));
        var project=db.SaveDraft("Prism OS · 窗口回归","lead","修复窗口状态并独立验收","隔离测试",
            [new("T1","builder","冻结窗口管理器接口","保存契约和基线测试结果")],
            [mock],null,null,folder,codexChats:candidates);
        db.PublishApproved(db.Approve(project.DraftId,project.Revision));
        var job=db.Claim()??throw new InvalidOperationException("fixture did not dispatch");
        db.MarkSend(job,"sent",null);
        db.Started(job);
        string projectDir=Path.Combine(root,"projects",ProjectCoordinator.ProjectScope(project.RunProject));
        var store=new ProjectStore(projectDir);
        store.Join("builder","codex",new(1,"test-a","test"),project.RunProject);
        store.Join("lead","antigravity",new(2,"test-b","test"),project.RunProject);
        store.Next("builder",null);
        store.Finish("builder","T1","接口已冻结。3 项基线测试通过。");
        Check(db.Status(project.DraftId).State=="complete","first completion missing");
        db.Beat();

        var screen=new PanelScreen(root,root);
        var window=screen.Window;
        var runs=screen.Control<ListBox>("RunList");
        var work=screen.Control<ListBox>("WorkRows");
        var receipts=screen.Control<ItemsControl>("ReceiptList");
        var outputs=screen.Control<ItemsControl>("OutputList");
        var search=screen.Control<TextBox>("RunSearch");
        TaskLine? Task(string id)=>work.Items.OfType<TaskLine>().FirstOrDefault(t=>t.Id==id);
        PanelRun? Current()=>runs.SelectedItem as PanelRun;
        var elapsed=new System.Diagnostics.Stopwatch();
        var timings=new Dictionary<string,double>();
        void BeginChange(){db.Beat();elapsed.Restart();}
        void Observed(string change)
        {
            window.UpdateLayout();
            timings.Add(change,Math.Round(elapsed.Elapsed.TotalMilliseconds,1));
        }
        TaskEvidence FileVersion(string file,string content)
        {
            string path=Path.Combine(folder,file);
            File.WriteAllText(path,content);
            return new([new ArtifactFile(path,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))]);
        }
        try
        {
            window.Show();
            screen.Wait(()=>runs.Items.Count==3);
            var pickerScope=screen.Control<ComboBox>("WorkspacePicker");
            Check(pickerScope.Items.Count==3,"workspace choices");
            pickerScope.SelectedIndex=1; // Docs
            screen.Wait(()=>runs.Items.Count==2 && runs.Items.OfType<PanelRun>().All(r=>r.Workspace==docs));
            search.Text="Prism";
            screen.Wait(()=>runs.Items.Count==0);
            screen.Click("ClearSearch");
            screen.Wait(()=>search.Text=="" && runs.Items.Count==2);
            pickerScope.SelectedIndex=0;
            screen.Wait(()=>runs.Items.Count==3);
            runs.SelectedItem=runs.Items.OfType<PanelRun>().Single(r=>r.Id==project.DraftId);
            screen.Wait(()=>screen.Text("TitleText")==project.Content.Project && Current()?.Stage=="complete" && Task("T1")?.State=="已交付");
            Check(screen.Text("ReturnLabel")=="已回传","first completion route");
            Check(screen.Control<AgentMark>("OriginIcon").Host=="antigravity" && screen.Control<AgentMark>("PeerIcon").Host=="codex","original route marks");

            // Do not reset the catalog, change the selection or trigger a refresh. The panel must observe the board itself.
            BeginChange();
            store.Assign("lead",new("T9","builder","修复重复启动时出现多个相同窗口的问题","连续打开两次，只保留一个窗口。",["T1"]));
            store.Assign("lead",new("T10","lead","独立复核窗口状态与键盘操作","复查窗口聚焦与跨桌面切换。",["T9"]));
            screen.Wait(()=>Task("T9")?.State=="待领取" && Task("T10")?.State=="等待依赖");
            Observed("appended");
            Check(Current()?.Stage!="complete" && screen.Text("SentLabel")!="已领取" &&
                screen.Text("ReturnLabel")!="已回传" && screen.Text("CountText")=="1 / 3","old completion leaked into T9");
            Check(Equals(work.SelectedValue,"T9"),"appended task did not receive focus");
            screen.Capture("appended.png");
            var unfinished=screen.Control<CheckBox>("Unfinished");
            unfinished.IsChecked=true;
            unfinished.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(work.Items.Count==2 && Task("T1") is null,"uncompleted filter");
            unfinished.IsChecked=false;
            unfinished.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            BeginChange();
            store.Next("builder",null);
            store.RecordNativeAction("builder","lead","Codex · 正在运行窗口状态测试");
            screen.Wait(()=>Task("T9")?.State=="已领取" && receipts.Items.OfType<TaskReceipt>().Any(r=>r.Text.Contains("窗口状态测试")));
            Observed("claimed");
            Check(screen.Text("SentLabel")=="已领取" && screen.Text("ReturnLabel")=="等待回传","running route");
            Check(Current()?.Stage=="working" && screen.Text("Headline").Contains("领取 T9") &&
                db.Status(project.DraftId,true).Display?.Stage=="working","stale queue overshadowed a live claim");
            screen.Capture("working.png");

            const string prompt="已有窗口在另一个桌面。再次打开时应切换桌面，还是将窗口移到当前桌面？";
            BeginChange();
            store.Block("builder","T9","window-policy","lead",prompt);
            screen.Wait(()=>Current()?.Stage=="question" && screen.Text("AskBrief")==prompt);
            Observed("question");
            Check(screen.Text("ProblemText")==prompt && screen.Control<TabItem>("QuestionsTab").Visibility==Visibility.Visible,
                "pending question invisible");
            var question=screen.Control<StackPanel>("PendingQuestion");
            var route=screen.Control<Grid>("RouteGrid");
            Check(question.IsVisible && !route.IsVisible && screen.Text("QuestionMessage")==prompt &&
                screen.Text("QuestionBy").Contains("Codex") && screen.Text("Headline").Contains("T9 等待 Antigravity 答复") &&
                screen.Text("CountText")=="1 / 3","question lost its participants, text, or delivery progress");
            Check(screen.Control<Button>("PrimaryAction").IsVisible && !screen.Control<Border>("Alert").IsVisible &&
                !screen.Control<Border>("BlockerCard").IsVisible && !receipts.Items.OfType<TaskReceipt>().Any(x=>x.Detail==prompt),
                "pending question or its navigation shown more than once");
            screen.Control<TabItem>("QuestionsTab").IsSelected=true;
            Check(!question.IsVisible && screen.Control<ItemsControl>("Conversations").Items.Count==1,
                "question repeated in the conversation tab");
            screen.Control<TabItem>("TasksTab").IsSelected=true;
            screen.Control<RadioButton>("AttentionRuns").IsChecked=true;
            screen.Wait(()=>runs.Items.Count<3 && Current()?.Id==project.DraftId);
            work.SelectedValue="T1";
            screen.Click("PrimaryAction");
            Check(Equals(work.SelectedValue,"T9"),"attention button did not find blocked work");
            screen.Capture("blocked.png");
            window.Width=802;window.Height=573;
            screen.Wait(()=>Grid.GetRow(screen.Control<Border>("Inspector"))==1);
            var picker=screen.Control<ComboBox>("CompactPicker");
            Check(picker.IsVisible && Equals(picker.SelectedValue,"T9"),"compact control lost selection");
            picker.SelectedValue="T10";
            Check(Equals(work.SelectedValue,"T10") && screen.Text("InspectId").Contains("T10"),"compact control did not switch tasks");
            picker.SelectedValue="T9";
            work.SelectedValue="T1";
            Check(Equals(picker.SelectedValue,"T1") && screen.Text("InspectId").Contains("T1"),"list to compact picker");
            unfinished.IsChecked=true;
            unfinished.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(picker.Items.Count==2 && Equals(picker.SelectedValue,work.SelectedValue) && picker.SelectedValue is "T9",
                "compact selection after hiding completed tasks");
            unfinished.IsChecked=false;
            unfinished.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(picker.Items.Count==3 && Equals(picker.SelectedValue,work.SelectedValue) && picker.SelectedValue is "T1",
                "compact selection after restoring completed tasks");
            picker.SelectedValue="T9";
            Check(question.IsVisible && screen.Control<Button>("PrimaryAction").IsVisible &&
                screen.Control<ScrollViewer>("PromptScroll").HorizontalOffset==0,"compact question lost navigation");
            screen.Capture("narrow.png");
            screen.Click("NavToggle");
            Check(screen.Control<Border>("Navigation").Visibility==Visibility.Collapsed,"sidebar toggle");
            screen.Click("NavToggle");
            window.Width=1312;window.Height=862;
            screen.Control<RadioButton>("AllRuns").IsChecked=true;
            screen.Wait(()=>runs.Items.Count==3 && Current()?.Id==project.DraftId);

            const string answer="切回窗口所属的桌面，再聚焦原窗口，保留其尺寸和位置。";
            BeginChange();
            store.Answer("lead","window-policy",answer);
            screen.Wait(()=>Task("T9")?.State=="待原负责人续办" && screen.Text("AnswerBrief")==answer);
            Observed("answer");
            Check(!question.IsVisible && route.IsVisible,"route missing after the question was answered");
            Check(screen.Text("SentLabel")!="已领取","answer treated as another pickup");
            BeginChange();
            store.Next("builder",null);
            store.Finish("builder","T9","启动器会聚焦已有窗口。8 项单元测试通过。",FileVersion("window-v1.txt","first version"));
            screen.Wait(()=>Task("T9")?.State=="已交付" && Task("T10")?.State=="待领取");
            Observed("firstDelivery");
            Check(Current()?.Stage!="complete","dependency skipped");
            BeginChange();
            store.Next("lead",null);
            store.Finish("lead","T10","窗口切换验证通过，跨桌面操作已复核。");
            screen.Wait(()=>Current()?.Stage=="complete" && outputs.Items.Count==3);
            Observed("dependentDelivered");
            var original=outputs.Items.OfType<DeliveredWork>().Single(d=>d.TaskId=="T9");
            const string feedback="从任务栏再次打开最小化窗口时，窗口仍不可见。请恢复并聚焦原窗口，补一条回归测试。";
            BeginChange();
            long review=store.RequestRework("lead","T9",original.Event,feedback);
            screen.Wait(()=>Current()?.Stage!="complete" && outputs.Items.OfType<DeliveredWork>().Any(d=>d.Review==feedback));
            Observed("rework");
            Check(screen.Text("BlockerText")==feedback && screen.Text("CountText")=="2 / 3","rework lost original feedback");
            screen.Capture("rework.png");
            BeginChange();
            store.Next("builder",null);
            store.Finish("builder","T9","已恢复最小化窗口并聚焦原实例。新增回归用例，9 项测试全部通过。",FileVersion("window-v2.txt","second version"),review);
            screen.Wait(()=>Current()?.Stage=="complete" && outputs.Items.Count==4);
            Observed("secondDelivery");
            var versions=outputs.Items.OfType<DeliveredWork>().Where(d=>d.TaskId=="T9").ToList();
            Check(versions.Count==2 && versions[0].IsCurrent && !versions[1].IsCurrent && versions[1].Review==feedback &&
                versions[0].OwnerVerified==true && versions[1].OwnerVerified is null &&
                versions[1].Event==original.Event && versions[0].Owner==versions[1].Owner &&
                versions[0].Files.Single().Sha256!=versions[1].Files.Single().Sha256,"rework version details");
            Check(screen.Text("ActionText").Contains("window-v2.txt"),"primary action selected old file");
            screen.Control<TabItem>("OutputsTab").IsSelected=true;
            var files=screen.Control<CheckBox>("FilesOnly");
            files.IsChecked=true;
            files.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(outputs.Items.Count==2 && screen.Text("OutputMessage").StartsWith("2 "),"file receipt filter");
            screen.Capture("versions.png");
            var artifact=versions[0].Files.Single().Path;
            File.Move(artifact,artifact+".moved");
            try
            {
                screen.Click("PrimaryAction");
                Check(screen.Text("Notice")=="此交付文件已移动。"+artifact,"missing file did not block the primary action");
                Button? LocateButton(DependencyObject parent)
                {
                    if (parent is Button {Tag:string path} button && path==artifact) return button;
                    for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
                        if (LocateButton(VisualTreeHelper.GetChild(parent,i)) is {} found) return found;
                    return null;
                }
                var locate=LocateButton(outputs)??throw new InvalidOperationException("missing file location button");
                locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(screen.Text("Notice")=="文件已移动或当前无法访问。"+artifact,"missing file did not block the location action");
            }
            finally {File.Move(artifact+".moved",artifact);}
            var outFilter=screen.Control<TextBox>("OutputSearch");
            outFilter.Text="   ";
            Check(outputs.Items.Count==2 && screen.Control<Button>("ClearOutput").Visibility==Visibility.Visible,
                "blank output filter hid file receipts or its clear affordance");
            outFilter.Text="T9 v2.txt";
            Check(outputs.Items.Count==1 && ((DeliveredWork)outputs.Items[0]).IsCurrent,"combined file and task search");
            outFilter.Text="v1.txt";
            Check(outputs.Items.Count==1 && !((DeliveredWork)outputs.Items[0]).IsCurrent,"previous version search");
            screen.Click("ClearOutput");
            Check(outFilter.Text=="" && outputs.Items.Count==2,"clearing text should retain the file filter");
            screen.Control<TabItem>("TasksTab").IsSelected=true;
            search.Text="T10 "+chat;
            screen.Wait(()=>runs.Items.Count==1 && Equals(work.SelectedValue,"T10"));
            var workSearch=screen.Control<TextBox>("WorkSearch");
            workSearch.Text="   ";
            Check(work.Items.Count==3 && screen.Control<Button>("ClearWork").Visibility==Visibility.Visible,
                "blank work search changed visible rows or hid its clear button");
            workSearch.Text="  重复   Codex  ";
            Check(work.Items.Count==1 && Task("T9") is not null,"extra spaces changed work search");
            workSearch.Text="重复 Codex";
            Check(work.Items.Count==1 && Task("T9") is not null,"task search did not filter by owner and title");
            workSearch.Text="__missing__";
            Check(work.Items.Count==0 && !screen.Control<Border>("Inspector").IsVisible,"task search left stale inspector");
            workSearch.Clear();
            Check(work.Items.Count==3 && Equals(work.SelectedValue,"T10"),"search lost current task");
            workSearch.Text="T9";
            screen.Click("ClearWork");
            Check(workSearch.Text=="" && work.Items.Count==3,"clear task filter did not restore the list");
            search.Text="文档 pi";
            screen.Wait(()=>runs.Items.Count==1 && Current()?.Id==draft.DraftId && screen.Text("TitleText")==draft.Content.Project);
            Check(screen.Control<TabItem>("QuestionsTab").Visibility==Visibility.Collapsed,"questions from another run");
            screen.Capture("draft.png");
            screen.Control<TabItem>("SettingsTab").IsSelected=true;
            Check((string)screen.Control<ListBox>("HostPicker").SelectedValue=="pi","draft default host");
            Check(screen.Control<AgentMark>("OriginIcon").Host=="codex" && screen.Control<AgentMark>("PeerIcon").Host=="pi","stale route marks");
            screen.CheckHostMarks();
            var models=screen.Control<ListBox>("Models");
            var depths=screen.Control<ListBox>("Efforts");
            models.SelectedIndex=2;depths.SelectedIndex=2;
            var menu=screen.Control<System.Windows.Controls.Primitives.Popup>("ModelMenu");
            var filter=screen.Control<TextBox>("ModelSearch");
            screen.Click("ModelPicker");
            screen.Wait(()=>menu.IsOpen);
            int allModels=models.Items.Count;
            filter.Text="   ";
            Check(models.Items.Count==allModels && models.SelectedIndex==2 &&
                screen.Control<Button>("ClearModels").Visibility==Visibility.Collapsed,
                "blank model search must preserve the selection without activating its filter");
            filter.Text="FAST local";
            Check(models.Items.Count==1 && models.SelectedIndex==-1,"model search changed the selected model");
            screen.Click("ClearModels");
            Check(filter.Text=="" && models.SelectedIndex==2,"clear model search lost the staged choice");
            filter.Text="no_such_model";
            Check(models.Items.Count==0,"unknown model matched the catalog");
            menu.IsOpen=false;
            screen.Wait(()=>filter.Text=="" && models.SelectedIndex==2);
            Check(depths.SelectedIndex==2,"closing the picker changed the staged depth");
            Check(settings.PiSettings(docs)==InferenceSettings.Inherit,"viewing changed saved defaults");
            screen.Click("SaveButton");
            Check(settings.PiSettings(docs)==new InferenceSettings("local/strong","high") &&
                settings.PiSettings(folder)==InferenceSettings.Inherit && settings.Settings(docs)==InferenceSettings.Inherit &&
                other.ReadDraft(draft.DraftId).Revision==draft.Revision,"model save crossed scope or mutated draft");
            models.SelectedIndex=1;
            Check(depths.Items.Count==2 && depths.SelectedIndex==0,"stale effort after model switch");
            screen.Click("ModelPicker");
            screen.Wait(()=>menu.IsOpen && models.ItemContainerGenerator.ContainerFromIndex(2) is ListBoxItem);
            var clicked=(ListBoxItem)models.ItemContainerGenerator.ContainerFromIndex(2);
            // WPF raises this direct event on the list with the hit element as OriginalSource.
            var rowClick=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=UIElement.PreviewMouseLeftButtonUpEvent,Source=clicked};
            models.RaiseEvent(rowClick);
            Check(rowClick.Handled,"model click was not consumed");
            screen.Wait(()=>!menu.IsOpen && screen.Text("ChosenModel")=="local/strong" && models.SelectedIndex==2);
            depths.SelectedIndex=2;
            screen.Click("ModelPicker");
            screen.Wait(()=>menu.IsOpen && filter.IsVisible);
            filter.Text="fast";
            models.SelectedIndex=0;
            var esc=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(filter),Environment.TickCount,Key.Escape)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            filter.RaiseEvent(esc);
            screen.Wait(()=>!menu.IsOpen && filter.Text=="" && models.SelectedIndex==2);
            Check(esc.Handled && depths.SelectedIndex==2 && screen.Text("ChosenModel")=="local/strong",
                "dismissal committed the highlighted model or changed effort");
            var modelPicker=screen.Control<Button>("ModelPicker");
            KeyEventArgs PickerKey(Key key)=>new(Keyboard.PrimaryDevice,PresentationSource.FromVisual(modelPicker),Environment.TickCount,key)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            var letter=PickerKey(Key.F);
            modelPicker.RaiseEvent(letter);
            Check(!menu.IsOpen && !letter.Handled,"plain F opened the model picker");
            foreach (var key in new[]{Key.Down,Key.F4})
            {
                var trigger=PickerKey(key);
                modelPicker.RaiseEvent(trigger);
                Check(trigger.Handled && menu.IsOpen,"model picker ignored "+key);
                menu.IsOpen=false;
                screen.Wait(()=>!filter.IsVisible);
            }
            // Window.KeyPressed has already consumed Ctrl+F. Exercise its handoff without synthesizing system input.
            var shortcut=PickerKey(Key.F);
            shortcut.Handled=true;
            var open=typeof(PanelWindow).GetMethod("OpenModelPicker",
                System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
            open.Invoke(window,[window,shortcut]);
            Check(menu.IsOpen,"the settings tab ignored the forwarded Ctrl+F");
            menu.IsOpen=false;
            screen.Wait(()=>!filter.IsVisible);
            screen.Click("ResetModel");screen.Click("SaveButton");
            Check(settings.PiSettings(docs)==InferenceSettings.Inherit,"reset did not remove custom default");
            CheckModelSwitch(screen,root,docs);
            screen.Control<TabItem>("TasksTab").IsSelected=true;
            search.Text="__no_match__";
            screen.Wait(()=>runs.Items.Count==0 && screen.Text("TitleText").Contains("没有匹配"));
            Check(work.Items.Count==0 && outputs.Items.Count==0 && !screen.Control<Button>("CopyRun").IsEnabled,"stale content in empty search");
            screen.Capture("empty.png");
            search.Clear();
            screen.Wait(()=>runs.Items.Count==3);
            runs.SelectedItem=runs.Items.OfType<PanelRun>().Single(r=>r.Id==pending.DraftId);
            screen.Wait(()=>screen.Text("TitleText")==pending.Content.Project && Task("T1")?.State=="待领取");
            screen.Capture("desktop.png");
            Check(screen.Text("ReturnLabel")!="已回传","unclaimed desktop job appeared complete");
            // Deliberately spoil one ownership record in this disposable fixture only.
            using(var connection=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                {DataSource=Path.Combine(projectDir,"project.sqlite"),Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite}.ToString()))
            {
                connection.Open();
                using var command=connection.CreateCommand();
                command.CommandText="UPDATE events SET actor='lead' WHERE task='T9' AND kind='completed'";
                Check(command.ExecuteNonQuery()==1,"ownership fixture");
            }
            runs.SelectedItem=runs.Items.OfType<PanelRun>().Single(r=>r.Id==project.DraftId);
            screen.Wait(()=>Current()?.Label=="待核对" && Task("T9")?.Label=="署名待核对");
            Check(screen.Text("CountText")=="2 / 3" && screen.Text("ReturnLabel")!="已回传" &&
                outputs.Items.OfType<DeliveredWork>().Single(o=>o.IsCurrent && o.TaskId=="T9").OwnerVerified==false,
                "substitute submission presented as owner evidence");
            screen.Click("PrimaryAction");
            Check(screen.Text("BlockerText").Contains("lead") && screen.Text("BlockerText").Contains("builder"),
                "ownership explanation lost the real and expected identities");
            screen.Capture("ownership.png");

            // Use the original Pi draft. The proposed folder must never be passed off as a receipt.
            var link=new PiConnection(docs,PiSessions.DedicatedId(root,docs,"pi"),Guid.NewGuid());
            Check(pi.Connect(link,"local/fast","low",false),"Pi connection");
            other.PublishApproved(other.Approve(draft.DraftId,draft.Revision));
            runs.SelectedItem=runs.Items.OfType<PanelRun>().Single(r=>r.Id==draft.DraftId);
            screen.Control<TabItem>("TasksTab").IsSelected=true;
            screen.Wait(()=>screen.Text("TitleText")==draft.Content.Project && Task("T1")?.State=="待领取" &&
                         screen.Control<StackPanel>("PiFolderRow").IsVisible);
            Check(screen.Text("PiFolderPath")==docs && screen.Text("PiFolderStatus").Contains("暂无目录回执"),
                "the proposal was counted as Pi confirming its workspace");
            var offered=other.PiOffers(link).Single();
            pi.Accepted(offered,link,"local/fast","low",docs);
            screen.Wait(()=>screen.Text("PiFolderStatus")=="Pi 工作目录与计划一致");
            Check(screen.Text("PiFolderPath")==docs && Task("T1")?.State=="待领取","Pi acceptance confused with claim");
            screen.Capture("pi-workspace.png");
            pi.Disconnect(link);
            string metrics=System.Text.Json.JsonSerializer.Serialize(timings);
            File.WriteAllText(Path.Combine(root,"refresh-ms.json"),metrics);
            Console.WriteLine("WPF board writes to observed controls (ms): "+metrics);
            Console.WriteLine("PASS panel scenarios: closed -> T9 pending -> claimed -> question -> answer -> T10 -> rework -> v2, navigation and filters. "+root);
            return 0;
        }
        finally {window.Close();}
    }
}
