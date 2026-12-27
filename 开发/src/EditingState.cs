using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

internal sealed partial class CenterForm
{
    // Memory only. Never retain a request, a preview stamp, an action, proxy credentials or a live control.
    private sealed class EditDraft
    {
        internal Dictionary<string,string> Values=new Dictionary<string,string>();
        internal CenterItem Profile;
        internal string[] Pages;
        internal RoutePageIndex Index;
        internal int Batch;
        internal bool ShowBatch,Manage,ShowProfiles;
        internal string Family;
    }
    private readonly Dictionary<string,EditDraft> drafts=new Dictionary<string,EditDraft>();
    private string draftKey;
    private static readonly HashSet<string> editablePages=new HashSet<string>{
        "Address","Route","Stack","Dns","Paths","Quality","Domain","Port","Firewall"};
    private static readonly HashSet<string> profileFields=new HashSet<string>{
        "_PathHost","_Bind","_Group","_Rank","_Wifi","_MatchNetwork","_MatchGateway","_Hotkey","_Icon","_Tint","_Favorite"};
    private void SaveEditing()
    {
        if(String.IsNullOrEmpty(draftKey) || !editablePages.Contains(Kind) || writing)return;
        var saved=new EditDraft();
        foreach(var entry in inputs) {
            var name=entry.Key;
            if(name.StartsWith("_") && !profileFields.Contains(name) && name!="_Automatic")continue;
            var box=entry.Value as TextBox;
            if(box!=null){if(!box.IsReadOnly)saved.Values[name]=box.Text;}
            else if(entry.Value is ComboBox)saved.Values[name]=Get(name);
        }
        if(Kind=="Address"){
            saved.Profile=loadedProfile;saved.ShowProfiles=showPlans;
            saved.Manage=C<Expander>("_Manage").IsExpanded;
            saved.Family=C<RadioButton>("Show6").IsChecked==true?"Show6":C<RadioButton>("ShowBoth").IsChecked==true?"ShowBoth":"Show4";
        }
        if(Kind=="Route") {
            routeDrafts[routeBatch]=C<TextBox>("_Lines").Text;
            saved.Pages=routeDrafts;saved.Index=pageIndex;saved.Batch=routeBatch;
            saved.ShowBatch=C<Expander>("_BatchPanel").IsExpanded;
        }
        drafts[draftKey]=saved;draftKey=null;
    }
    private void PrepareEditing()
    {
        draftKey=null;
        if(!editablePages.Contains(Kind))return;
        if(Selected==null && !Global)return;
        draftKey=Kind+"\n"+(Selected==null?"local":ViewKey(new CenterRequest("Read",Kind,Selected)));
        EditDraft draft;
        if(quickToken!="" || !drafts.TryGetValue(draftKey,out draft)){
            if(Kind=="Address")C<RadioButton>("Show4").IsChecked=true;
            return;
        }
        bool pending=loading;loading=true;
        try{
            foreach(var pair in draft.Values)Set(pair.Key,pair.Value);
            if(Kind=="Address"){
                loadedProfile=draft.Profile;showPlans=draft.ShowProfiles;
                C<Expander>("_Manage").IsExpanded=draft.Manage;
                C<RadioButton>(draft.Family).IsChecked=true;
            }
            if(Kind=="Route"){
                routeDrafts=draft.Pages;pageIndex=draft.Index;routeBatch=draft.Batch;RouteBatch(0);
                C<Expander>("_BatchPanel").IsExpanded=draft.ShowBatch;UpdateCidr();
            }
            UpdateFields();
        }finally{loading=pending;}
    }
    private void RestoreAfterListing(CenterRequest req)
    {
        EditDraft draft;
        if(!req.OnVisit || draftKey==null || (req.Kind!="Route" && req.Kind!="Stack") || !drafts.TryGetValue(draftKey,out draft))return;
        bool prev=loading;loading=true;
        try{
            foreach(var item in draft.Values)Set(item.Key,item.Value);
            if(Kind=="Route")UpdateCidr();
            UpdateFields();
        }finally{loading=prev;}
    }
    private void ClearEditing()
    {
        if(draftKey!=null)drafts.Remove(draftKey);
    }
}
