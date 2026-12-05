using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using Uri = Android.Net.Uri;

namespace SeaClear.Pocket;

internal sealed class PocketItem(Uri uri, string id, string name, bool isVideo)
{
    public Uri Uri { get; } = uri;
    public string Name { get; } = name;
    public bool IsVideo { get; } = isVideo;
    public bool Flagged { get; set; }
    internal string DocumentId { get; } = id;
    internal (DateTime Value, bool Utc)? Capture { get; set; }
    internal bool MetadataChecked { get; set; }
    internal bool BlurChecked { get; set; }
    internal bool? Blurry { get; set; }
    internal bool ClipChecked { get; set; }
    internal string? UnsupportedReason { get; set; }
    internal IReadOnlyList<PocketItem> Burst { get; set; } = [];
}

public partial class MainActivity
{
    private enum FolderFilter { All, Photos, Videos, Blurry }

    private Uri? folderTree;
    private List<PocketItem> folderItems = [];
    private PocketItem[] folderShown = [];
    private FolderFilter folderFilter;
    private bool folderVisible;
    private string folderTitle = "Choose a folder of photos and videos.";
    private string folderProgress = "", folderNotice = "";
    private TextView? folderHeading, folderStatus;
    private Button? folderResume, folderFlags;
    private readonly Dictionary<FolderFilter, Button> folderFilters = [];
    private FolderAdapter? folderAdapter;
    private ListView? folderList;
    private bool folderScrollToLast;
    private string? folderLastDocument;
    private Dictionary<string, PocketItem> folderById = new(StringComparer.Ordinal);
    private int folderVideos, folderBlurry;
    private Dictionary<string, string> folderMarked = new(StringComparer.Ordinal);

    private int FolderDp(int value) => (int)(Resources!.DisplayMetrics!.Density * value + 0.5f);

    private void ShowFolder()
    {
        folderVisible = true;
        folderBurstStrip = null;
        folderScrollToLast = true;
        var page = new LinearLayout(this) { Orientation = Orientation.Vertical };
        page.SetPadding(FolderDp(8), FolderDp(8), FolderDp(8), 0);
        folderHeading = new TextView(this) { TextSize = 20 };
        page.AddView(folderHeading);
        var actions = FolderButtonRow(page);
        AddFolderButton(actions, "Choose folder", ChooseFolder);
        AddFolderButton(actions, "Refresh", RefreshFolder);
        folderFlags = AddFolderButton(actions, "Flagged", ShowMarkedDocuments);
        folderResume = AddFolderButton(FolderButtonRow(page), "Resume review", () =>
        {
            if (LastFolderItem() is { } item)
                OpenReview(item);
        });
        var filters = FolderButtonRow(page);
        folderFilters.Clear();
        foreach (var filter in Enum.GetValues<FolderFilter>())
            folderFilters.Add(filter, AddFolderButton(filters, filter.ToString(), () =>
            {
                folderFilter = filter;
                folderScrollToLast = false;
                UpdateFolderRows();
            }));
        folderStatus = new TextView(this);
        page.AddView(folderStatus);
        var list = folderList = new ListView(this);
        folderAdapter = new FolderAdapter(this);
        list.Adapter = folderAdapter;
        list.ItemClick += (_, e) =>
        {
            if ((uint)e.Position < (uint)folderShown.Length)
                OpenReview(folderShown[e.Position]);
        };
        page.AddView(list, new LinearLayout.LayoutParams(-1, 0, 1));
        SetContentView(page);
        UpdateFolderRows();
        ResumeFolderWork();
    }

    private LinearLayout FolderButtonRow(LinearLayout page)
    {
        var scroll = new HorizontalScrollView(this) { HorizontalScrollBarEnabled = false };
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        scroll.AddView(row);
        page.AddView(scroll);
        return row;
    }

    private Button AddFolderButton(LinearLayout row, string text, Action action)
    {
        var button = new Button(this) { Text = text };
        button.Click += (_, _) => action();
        row.AddView(button);
        return button;
    }

    private PocketItem? LastFolderItem() => folderLastDocument is not null ? folderById.GetValueOrDefault(folderLastDocument) : null;

    private void UpdateFolderRows(bool refilter = true)
    {
        if (refilter)
            folderShown = folderFilter switch
            {
                FolderFilter.Photos => folderItems.Where(i => !i.IsVideo).ToArray(),
                FolderFilter.Videos => folderItems.Where(i => i.IsVideo).ToArray(),
                FolderFilter.Blurry => folderItems.Where(i => i.Blurry == true).ToArray(),
                _ => folderItems.ToArray()
            };
        if (!folderVisible || folderStatus is null || IsDestroyed)
            return;
        folderHeading!.Text = folderTitle;
        foreach (var (filter, button) in folderFilters)
        {
            button.Enabled = filter != folderFilter;
            button.Text = filter switch
            {
                FolderFilter.All => $"All ({folderItems.Count})",
                FolderFilter.Photos => $"Photos ({folderItems.Count - folderVideos})",
                FolderFilter.Videos => $"Videos ({folderVideos})",
                _ => $"Review blurry ({folderBlurry})"
            };
        }
        var last = LastFolderItem();
        folderResume!.Visibility = last is null ? ViewStates.Gone : ViewStates.Visible;
        folderResume.Text = $"Resume: {last?.Name}";
        folderFlags!.Enabled = folderMarked.Count > 0 && !folderTrashBusy;
        folderFlags.Text = $"Flagged ({folderMarked.Count})";
        folderStatus.Text = string.Join("\n", new[] { folderNotice, folderProgress }.Where(s => s.Length != 0));
        folderAdapter?.NotifyDataSetChanged();
        if (folderScrollToLast && last is not null)
        {
            int position = Array.IndexOf(folderShown, last);
            if (position >= 0)
            {
                folderList?.SetSelection(position);
                folderScrollToLast = false;
            }
        }
    }

    private void RememberItem(PocketItem item)
    {
        folderVisible = false;
        folderBurstStrip = null;
        if (folderTree is null || folderById.GetValueOrDefault(item.DocumentId) != item)
            return;
        folderLastDocument = item.DocumentId;
        FolderPreferences(folderTree).Edit()!.PutString("last", item.DocumentId)!.Apply();
        ResumeFolderWork();
    }

    private void SetFlag(PocketItem item, bool flagged)
    {
        if (folderTree is null || folderById.GetValueOrDefault(item.DocumentId) != item)
            return;
        item.Flagged = flagged;
        var edit = FolderPreferences(folderTree).Edit()!;
        if (flagged)
        {
            edit.PutString(FlagPrefix + item.DocumentId, item.Name);
            folderMarked[item.DocumentId] = item.Name;
        }
        else
        {
            edit.Remove(FlagPrefix + item.DocumentId);
            folderMarked.Remove(item.DocumentId);
        }
        edit.Apply();
        UpdateFolderRows(false);
    }

    private PocketItem? Neighbor(PocketItem item, int delta)
    {
        IReadOnlyList<PocketItem> list = folderShown;
        int index = Array.IndexOf(folderShown, item);
        if (index < 0)
        {
            list = folderItems;
            index = folderItems.IndexOf(item);
        }
        int next = index + delta;
        return index >= 0 && next >= 0 && next < list.Count ? list[next] : null;
    }

    private static IReadOnlyList<PocketItem> BurstOf(PocketItem item) => item.Burst;

    private (HorizontalScrollView Container, PocketItem Item)? folderBurstStrip;

    private void AddFolderBurstStrip(LinearLayout controls, PocketItem item)
    {
        var strip = new HorizontalScrollView(this);
        controls.AddView(strip, new LinearLayout.LayoutParams(-1, -2));
        folderBurstStrip = (strip, item);
        RefreshFolderBurstStrip();
    }

    private void RefreshFolderBurstStrip(int first = -1)
    {
        if (folderBurstStrip is not { } strip || IsDestroyed) return;
        strip.Container.RemoveAllViews();
        strip.Container.Visibility = strip.Item.Burst.Count > 1 ? ViewStates.Visible : ViewStates.Gone;
        if (strip.Item.Burst.Count <= 1) return;
        // Keep view/thumbnail work bounded even for long action-camera bursts.
        var members = strip.Item.Burst;
        const int pageSize = 16;
        if (first < 0)
        {
            int current = 0;
            while (current < members.Count && members[current] != strip.Item) current++;
            first = current / pageSize * pageSize;
        }
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        strip.Container.AddView(row);
        if (first > 0) AddFolderButton(row, "Earlier", () => RefreshFolderBurstStrip(first - pageSize));
        View? selected = null;
        for (int i = first; i < Math.Min(first + pageSize, members.Count); i++)
        {
            var member = members[i];
            var image = new ImageView(this) { ContentDescription = $"{member.Name}, burst item {i + 1} of {members.Count}" };
            image.SetScaleType(ImageView.ScaleType.CenterCrop);
            if (member == strip.Item)
            {
                image.SetBackgroundColor(Android.Graphics.Color.White);
                int pad = FolderDp(3);
                image.SetPadding(pad, pad, pad, pad);
                selected = image;
            }
            else
            {
                image.Focusable = true;
                image.Click += (_, _) => OpenReview(member);
            }
            row.AddView(image, FolderDp(60), FolderDp(60));
            BindFolderThumbnail(image, member);
        }
        if (first + pageSize < members.Count) AddFolderButton(row, "Later", () => RefreshFolderBurstStrip(first + pageSize));
        strip.Container.Post(() => strip.Container.ScrollTo(Math.Max(0, (selected?.Left ?? 0) - FolderDp(60)), 0));
    }

    private sealed class FolderAdapter(MainActivity host) : BaseAdapter<PocketItem>
    {
        public override PocketItem this[int position] => host.folderShown[position];
        public override int Count => host.folderShown.Length;
        public override long GetItemId(int position) => position;
        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var row = convertView as FolderRow ?? new FolderRow(host);
            var item = this[position];
            row.Label.Text = $"{item.Name}\n{(item.IsVideo ? "Video" : "Photo")}"
                + (item.UnsupportedReason is { } reason ? $" · Unsupported: {reason}" : "")
                + (item.Blurry == true ? " · Possibly blurry" : "")
                + (item.BlurChecked && item.Blurry is null ? " · Blur unavailable" : "")
                + (item.Burst.Count > 1 ? $" · Burst ({item.Burst.Count})" : "")
                + (item.Flagged ? " · Flagged for removal" : "");
            host.BindFolderThumbnail(row.Image, item);
            return row;
        }
    }

    private sealed class FolderRow : LinearLayout
    {
        internal ImageView Image { get; }
        internal TextView Label { get; }
        internal FolderRow(MainActivity host) : base(host)
        {
            SetGravity(GravityFlags.CenterVertical);
            Image = new ImageView(host);
            Image.SetScaleType(ImageView.ScaleType.CenterCrop);
            AddView(Image, host.FolderDp(64), host.FolderDp(64));
            Label = new TextView(host) { TextSize = 16 };
            Label.SetPadding(host.FolderDp(8), 0, 0, 0);
            AddView(Label, new LayoutParams(0, -2, 1));
        }
    }
}
