using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace HarnessBridge.Panel;

public partial class PanelWindow
{
    internal string? InitialSettingsHost { get; set; }
    private CodexModelChoice? stagedModel;
    private void BindSettings(string? workspace,PanelRun? run,PlanProgress? state)
    {
        piSettings=false;
        modelRead?.Cancel();modelVersion++;modelLoaded=false;settingsBound=true;settingsFolder=workspace;settingsRun=run?.Id;
        editingDraft=state?.State=="draft" && state.Proposal?.Targets.Any(t=>t.Host=="codex")==true?run:null;
        ApplyDraft.IsEnabled=editingDraft is not null;ApplyDraft.Visibility=Visible(editingDraft is not null);ApplyDraft.IsChecked=false;
        saved=workspace is null?InferenceSettings.Inherit:panel.Settings(workspace);
        choices=[];ShowModels(saved);
        var targets=state?.Deliveries.Select(t=>t.Host).Concat(state.Proposal?.Targets.Select(t=>t.Host)??[]).Distinct().ToList()??[];
        HostPicker.ItemsSource=Hosts.Concat(targets.Where(id=>!Hosts.Any(h=>h.Id==id)).Select(id=>new HostOption(id,RunView.Host(id)))).ToList();
        var selectedHost=(WorkRows.SelectedItem as TaskLine)?.Host;
        bool openSettings=InitialSettingsHost is not null &&
            string.Equals(workspace,scope,StringComparison.OrdinalIgnoreCase);
        HostPicker.SelectedValue=openSettings?InitialSettingsHost:
            selectedHost is not null && targets.Contains(selectedHost)?selectedHost:targets.FirstOrDefault()??"codex";
        InitialSettingsHost=null;
        SelectHost();
        if(openSettings)
        {
            SettingsTab.IsSelected=true;
            ModelPicker.Focus();
        }
    }


    private void UpdateSettingsReceipt()
    {
        if(HostPicker.SelectedValue is not string host)return;
        var peer=snapshot?.Deliveries.FirstOrDefault(p=>p.Host==host);
        CopyReported.Visibility=Visible(peer?.ReportedModel is {} name && choices.Any(m=>m.Matches(name) &&
            (peer.ReportedEffort is null || m.Efforts.Contains(peer.ReportedEffort))));
        NativeDepth.Text=peer?.ReportedModel is {} model?"实际模型   "+model+"  /  "+(peer.ReportedEffort??"档位未报告"):
            peer?.Pi is {Online:true} pi?"Pi 当前设置   "+pi.Model+"  /  "+pi.Effort:
            peer is null?"本次未向此宿主派工。":"尚未收到具体模型回执。";
        if(host=="pi" && peer?.ReportedModel is {} reported && snapshot?.Model is {} planned && reported!=planned)
            NativeDepth.Text=$"原始回执   {reported}  /  {peer.ReportedEffort??"档位未报告"}"+
                Environment.NewLine+$"计划型号   {planned}（与回执不一致）";
        NativeModel.Text=RunView.Host(host)+" 在原聊天中选择模型与推理深度";
        DesktopInfo.Text=NativeDepth.Text;
        if (peer?.GrokDesktop is {} seen) GrokMessage.Text=Clock(seen.At)+"   "+seen.Description;
        SavedDefault.Text=saved==InferenceSettings.Inherit?"工程偏好   尚未保存":
            "已保存   "+(saved.Model??"沿用模型")+"  /  "+(saved.Effort??"沿用档位");
    }

    private void UseReported(object sender,RoutedEventArgs e)
    {
        if (HostPicker.SelectedValue is not string host ||
            snapshot?.Deliveries.FirstOrDefault(p=>p.Host==host) is not {ReportedModel:{} name} peer ||
            choices.FirstOrDefault(m=>m.Matches(name)) is not {} choice ||
            (peer.ReportedEffort is {} depth && !choice.Efforts.Contains(depth)))return;
        ShowModels(new(choice.Model,peer.ReportedEffort));
        Models.ScrollIntoView(choice);
        SettingsMessage.Text="已选用本次设置。保存后对新计划生效。";
    }

    private void SelectHost()
    {
        ModelMenu.IsOpen=false;
        string? host=HostPicker.SelectedValue as string;
        bool codex=host=="codex",grok=host=="grok-build",piHost=host=="pi";
        CodexSettings.Visibility=Visible(codex || piHost);
        DesktopScroll.Visibility=DesktopSettings.Visibility=Visible(!codex && !piHost);
        GrokControls.Visibility=Visible(grok);
        ApplyDraft.IsEnabled=codex && editingDraft is not null;
        ApplyDraft.Visibility=Visible(ApplyDraft.IsEnabled);
        if(!codex){ApplyDraft.IsChecked=false;modelVersion++;modelRead?.Cancel();modelRead=null;}
        if (piSettings!=piHost)
        {
            modelRead?.Cancel();modelVersion++;modelLoaded=false;
            piSettings=piHost;choices=[];
            saved=settingsFolder is null ? InferenceSettings.Inherit : piHost?panel.PiSettings(settingsFolder):panel.Settings(settingsFolder);
            ShowModels(saved);
        }
        var peer=snapshot?.Deliveries.FirstOrDefault(p=>p.Host==host);
        bool assigned=peer is not null || snapshot?.Proposal?.Targets.Any(t=>t.Host==host)==true;
        SettingsScope.ToolTip=settingsFolder;
        SettingsScope.Text=settingsFolder is null?"先选择工程。":
            piHost?$"当前工程  {Path.GetFileName(settingsFolder)}     ·     保存后用于此工程后续单独派给 Pi 的计划。":
            codex?(assigned && snapshot?.State=="draft"?"保存为工程默认值，也可以同时更新所选草案。":"保存后用于本工程下一份派给 Codex 的草案。"):
            assigned?"本次派工沿用目标聊天的设置。":"当前运行未向此宿主派工。";
        ReadButton.IsEnabled=settingsFolder is not null;
        SaveButton.IsEnabled=codex && modelLoaded;
        GrokMessage.Text="";
        UpdateSettingsReceipt();
        if(piHost)LoadPiModels();
        else if(codex && !modelLoaded)
        {
            SettingsMessage.Text=settingsFolder is null?"先选择工程。":"打开本页后读取 Codex 的可用模型和推理档位。";
            if(SettingsTab.IsSelected && settingsFolder is not null)_=LoadModelsAsync();
        }
    }

    private void LoadPiModels()
    {
        modelLoaded=false;
        SaveButton.IsEnabled=false;
        if (settingsFolder is not {} folder) {SettingsMessage.Text="先选择工程。";return;}
        try
        {
            saved=panel.PiSettings(folder);
            choices=panel.PiModels(folder);
            modelLoaded=choices.Count>0 || saved!=InferenceSettings.Inherit;
            ShowModels(saved,requireChoice:saved==InferenceSettings.Inherit);
            SettingsMessage.Text=choices.Count==0?"本工程还没有 Pi 模型清单。首次接单或在 Pi 中使用 /bifrost 后重新读取。":
                $"本工程最近一次 Pi 连接提供了 {choices.Count} 个可用模型。派工前会再次核对。";
        }
        catch(Exception ex) { SettingsMessage.Text="未能读取 Pi 设置。"+ex.Message; }
    }
    private void HostChanged(object sender,SelectionChangedEventArgs e)
    {if(!binding && IsLoaded)SelectHost();}
    private async void RunChanged(object sender,SelectionChangedEventArgs e)
    {if(!binding && IsLoaded){actionNotice=null;selectionVersion++;await RefreshAsync();}}
    private async void TabChanged(object sender,SelectionChangedEventArgs e)
    {
        if (e.Source==Tabs && IsLoaded)
        {
            if(!SettingsTab.IsSelected)ModelMenu.IsOpen=false;
            LayoutBanner();
        }
        if(e.Source==Tabs && SettingsTab.IsSelected && HostPicker.SelectedValue as string=="codex" && !modelLoaded && modelRead is null)
            await LoadModelsAsync();
    }
    private void ShowModels(InferenceSettings value,bool requireChoice=false)
    {
        modelBinding=true;
        try
        {
            ModelSearch.Clear();
            stagedModel=requireChoice?null:choices.FirstOrDefault(m=>m.Matches(value.Model))??Inherit;
            if (value.Model is {} old && stagedModel==Inherit)
                stagedModel=new(old,old,old+"（已保存）",[],false);
            UpdateModelList();
            ShowDepths(stagedModel,value.Effort);
            UpdateSettingsReceipt();
        }
        finally {modelBinding=false;}
    }

    private void OpenModelPicker(object sender,RoutedEventArgs e)
    {
        ModelPicker.BringIntoView();
        ModelMenu.IsOpen=true;
    }
    private void PickerKeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key is not (Key.Down or Key.F4))return;
        e.Handled=true;
        OpenModelPicker(sender,e);
    }
    private void ModelMenuOpened(object sender,EventArgs e)
    {
        ModelSearch.Focus();
        ModelSearch.SelectAll();
        if(Models.SelectedItem is {} selected)Models.ScrollIntoView(selected);
    }
    private void ModelMenuClosed(object sender,EventArgs e)
    {
        // Browsing or dismissing the menu must not change the selected model.
        modelBinding=true;
        try {ModelSearch.Clear();UpdateModelList();}
        finally {modelBinding=false;}
    }
    private void ModelMenuKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape)
        {
            e.Handled=true;
            ModelMenu.IsOpen=false;
            ModelPicker.Focus();
        }
        else if(e.Key==Key.Enter && (ModelSearch.IsKeyboardFocusWithin || Models.IsKeyboardFocusWithin))
        {
            e.Handled=true;
            if(Models.SelectedItem is CodexModelChoice chosen)ChooseModel(chosen);
            else if(Models.Items.Count==1 && Models.Items[0] is CodexModelChoice sole)ChooseModel(sole);
        }
        else if(e.Key==Key.Down && ModelSearch.IsKeyboardFocusWithin && Models.Items.Count>0)
        {
            e.Handled=true;
            if(Models.SelectedIndex<0)Models.SelectedIndex=0;
            Models.ScrollIntoView(Models.SelectedItem);
            Models.UpdateLayout();
            (Models.ItemContainerGenerator.ContainerFromIndex(Models.SelectedIndex) as ListBoxItem)?.Focus();
        }
    }
    private void PickModelRow(object sender,MouseButtonEventArgs e)
    {
        if(e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Models,source) is ListBoxItem { DataContext:CodexModelChoice choice })
        {
            e.Handled=true;
            ChooseModel(choice);
        }
    }
    private void ChooseModel(CodexModelChoice choice)
    {
        StageModel(choice);
        ModelMenu.IsOpen=false;
        ModelPicker.Focus();
    }

    private void UpdateModelList()
    {
        string[] words=ModelSearch.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        var items=new List<CodexModelChoice>{Inherit};
        items.AddRange(choices);
        if(stagedModel is not null && !items.Contains(stagedModel))items.Add(stagedModel);
        if(words.Length>0)
            items=items.Where(m=>words.All(word=>
                m.Name.Contains(word,StringComparison.OrdinalIgnoreCase)||m.Model.Contains(word,StringComparison.OrdinalIgnoreCase)||
                m.Id.Contains(word,StringComparison.OrdinalIgnoreCase))).ToList();
        Models.ItemsSource=items;
        if(stagedModel is not null && items.Contains(stagedModel))
        {
            Models.SelectedItem=stagedModel;
            Models.ScrollIntoView(stagedModel);
        }
        else
        {
            Models.SelectedIndex=-1;
            if(items.Count>0)Models.ScrollIntoView(items[0]);
        }
        ModelLabel.Text=words.Length>0?"搜索结果   "+items.Count:"可用模型   "+choices.Count;
        ModelPicker.IsEnabled=choices.Count>0 || saved.Model is not null;
        ClearModels.Visibility=Visible(words.Length>0);
        NoModels.Visibility=Visible(items.Count==0);
    }
    private void SearchModels(object sender,TextChangedEventArgs e)
    {
        if(modelBinding || !IsLoaded)return;
        modelBinding=true;
        try{UpdateModelList();}finally{modelBinding=false;}
    }
    private void ClearModelFilter(object sender,RoutedEventArgs e){ModelSearch.Clear();ModelSearch.Focus();}
    private void InheritClicked(object sender,RoutedEventArgs e)
    {
        ShowModels(InferenceSettings.Inherit);
        SettingsMessage.Text="保存后，下一份计划会沿用原聊天的设置。";
    }

    private void EffortChanged(object sender,SelectionChangedEventArgs e)
    {
        if(modelBinding || !IsLoaded || Efforts.SelectedItem is not Depth level || stagedModel is null)return;
        bool dirty=(stagedModel==Inherit?null:stagedModel.Model)!=saved.Model || level.Value!=saved.Effort;
        SettingsMessage.Text=dirty?"设置已更改，保存后对新计划生效。":"与已保存的默认值一致。";
    }

    private void ShowDepths(CodexModelChoice? model,string? selected)
    {
        if(piSettings)SaveButton.IsEnabled=modelLoaded && model is not null;
        EffortHint.Visibility=Visible(model is null);
        if(model is null)
        {
            ChosenModel.Text=choices.Count>0?"请选择模型":"未读取到模型";
            ChosenModel.ToolTip=ChosenModel.Text;
            System.Windows.Automation.AutomationProperties.SetName(ModelPicker,"选择模型");
            Efforts.ItemsSource=null;
            return;
        }
        ChosenModel.Text=model==Inherit?"沿用原聊天":model.Model;
        ChosenModel.ToolTip=ChosenModel.Text;
        System.Windows.Automation.AutomationProperties.SetName(ModelPicker,"选择模型，当前"+ChosenModel.Text);
        var available=model==Inherit?choices.SelectMany(x=>x.Efforts).Distinct().ToList():model.Efforts.ToList();
        if (selected is not null && !available.Contains(selected)) available.Add(selected);
        var items=new List<Depth>{new(null,"沿用")};
        items.AddRange(available.Select(e=>new Depth(e,e)));
        Efforts.ItemsSource=items;Efforts.SelectedItem=items.FirstOrDefault(d=>d.Value==selected)??items[0];
    }

    private async Task LoadModelsAsync()
    {
        if (settingsFolder is not {} folder || closed || HostPicker.SelectedValue as string!="codex") return;
        modelRead?.Cancel();
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(18));
        modelRead=cancel;int version=++modelVersion;modelLoaded=false;
        ReadButton.IsEnabled=false;SaveButton.IsEnabled=false;SettingsMessage.Text="正在读取 Codex 模型和可用推理档位…";
        try
        {
            var options=await ProjectPanel.ModelsAsync(folder,cancel.Token);
            if (closed || version!=modelVersion) return;
            choices=options;modelLoaded=true;ShowModels(saved);
            SettingsMessage.Text=$"Codex 返回 {options.Count} 个可用模型。";
        }
        catch (Exception ex)
        {
            if (!closed && version==modelVersion) SettingsMessage.Text="读取模型失败。可检查 Codex 是否已安装后重新读取。"+ex.Message;
        }
        finally
        {
            if (ReferenceEquals(modelRead,cancel)) modelRead=null;
            if (!closed && version==modelVersion) { ReadButton.IsEnabled=true;SaveButton.IsEnabled=modelLoaded; }
        }
    }

    private async void SaveSettings(object sender,RoutedEventArgs e)
    {
        if (!modelLoaded || settingsFolder is not {} folder || stagedModel is not CodexModelChoice choice || Efforts.SelectedItem is not Depth depth) return;
        if (choice!=Inherit && !choices.Contains(choice)) {SettingsMessage.Text="请从本次宿主返回的清单重新选择模型。";return;}
        if (choice!=Inherit && depth.Value is {} requested && !choice.Efforts.Contains(requested))
        {SettingsMessage.Text="所选模型当前未返回这个推理档位，请重新选择。";return;}
        var setting=new InferenceSettings(choice==Inherit?null:choice.Model,depth.Value);
        bool update=ApplyDraft.IsEnabled && ApplyDraft.IsChecked==true;
        try
        {
            if (piSettings)
            {
                panel.SavePi(folder,setting);saved=setting;UpdateSettingsReceipt();
                SettingsMessage.Text=setting==InferenceSettings.Inherit?"已清除本工程的 Pi 默认值。":
                    "已保存本工程的 Pi 偏好。下次派工前可在发起聊天核对。";
                return;
            }
            panel.Save(folder,setting,update?editingDraft:null);saved=setting;UpdateSettingsReceipt();
            if (update) {editingDraft=panel.Runs(folder).First(r=>r.Id==editingDraft!.Id);await RefreshAsync();}
            SettingsMessage.Text=update?"已保存，发起聊天需确认新修订的草案。":"已保存，下一个新建的 Codex 工作计划会使用此设置。";
        }
        catch (Exception ex) {SettingsMessage.Text=ex.Message;}
    }

    private void ModelChanged(object sender,SelectionChangedEventArgs e)
    {
        if (modelBinding || ModelMenu.IsOpen || Models.SelectedItem is not CodexModelChoice choice) return;
        StageModel(choice);
    }
    private void StageModel(CodexModelChoice choice)
    {
        stagedModel=choice;
        string? prior=(Efforts.SelectedItem as Depth)?.Value;
        ShowDepths(choice,prior is not null && (choice==Inherit || choice.Efforts.Contains(prior))?prior:null);
    }
    private async void ReloadModels(object sender,RoutedEventArgs e)
    {
        if (settingsFolder is not {} folder) return;
        if (piSettings) { LoadPiModels(); return; }
        try
        {
            saved=panel.Settings(folder);
            if (currentRun is {} run)
            {
                var p=panel.Status(run);
                editingDraft=p.State=="draft" && p.Proposal?.Targets.Any(t=>t.Host=="codex")==true ? run with {Revision=p.Revision} : null;
                ApplyDraft.IsEnabled=editingDraft is not null;
                ApplyDraft.Visibility=Visible(editingDraft is not null);
            }
            await LoadModelsAsync();
        }
        catch (Exception ex) {SettingsMessage.Text=ex.Message;}
    }
    private void InstallGrokHook(object sender,RoutedEventArgs e)
    {
        if (settingsFolder is not {} folder) {GrokMessage.Text="先选择已接入 Grok MCP 的工程目录。";return;}
        try
        {
            var owners=currentRun is {} run ? panel.Status(run).Deliveries.Where(d=>d.Host=="grok-build").Select(d=>d.Agent).Distinct().ToArray() : [];
            if (owners.Length>1) {GrokMessage.Text="本运行有多个 Grok 成员，请在各自的专用工程设置监听。";return;}
            var exe=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Mcp","HarnessBridge.Mcp.exe"));
            GrokHookInstall.Install(folder,panel.DataRoot,exe,owners.FirstOrDefault()??"grok");
            GrokMessage.Text="工程钩子已写入。Grok 下次成功接单后，宿主将在该聊天结束回合时进入待机。";
        }
        catch (Exception ex) {GrokMessage.Text=ex.Message;}
    }
    private async void PrepareNextGrok(object sender,RoutedEventArgs e)
    {
        if (settingsFolder is not {} folder || currentRun is not {} run) return;
        try
        {
            var owner=panel.Status(run).Deliveries.Single(d=>d.Host=="grok-build").Agent;
            var exe=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Mcp","HarnessBridge.Mcp.exe"));
            GrokHookInstall.Install(folder,panel.DataRoot,exe,owner);
            GrokDesktopIntake.Prepare(panel.DataRoot,run.Origin,run.Id,owner);
            GrokMessage.Text="原票已登记。Grok 桌面创建本工程的新聊天时，桥将把这张票交给它。";
            await RefreshAsync();
        }
        catch (Exception ex) {GrokMessage.Text=ex.Message;}
    }
}
