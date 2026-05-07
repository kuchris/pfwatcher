using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace PFWatcher;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/pfwatcher";
    private const int MaxListings = 300;

    [PluginService]
    internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;

    [PluginService]
    internal static ICommandManager CommandManager { get; private set; } = null!;

    [PluginService]
    internal static IPartyFinderGui PartyFinderGui { get; private set; } = null!;

    [PluginService]
    internal static IPluginLog Log { get; private set; } = null!;

    private readonly object listingLock = new();
    private readonly Dictionary<ulong, ListingSnapshot> listingsById = new();
    private readonly List<ulong> listingOrder = [];

    private bool visible;
    private ulong? selectedListingId;
    private DetailSnapshot? selectedDetail;
    private string status = "Open Party Finder and refresh listings.";

    public Plugin()
    {
        CommandManager.AddHandler(
            CommandName,
            new CommandInfo(this.OnCommand)
            {
                HelpMessage = "Open the PF Watcher window.",
            });

        PartyFinderGui.ReceiveListing += this.OnReceiveListing;
        PluginInterface.UiBuilder.Draw += this.DrawUi;
        PluginInterface.UiBuilder.OpenMainUi += this.OpenMainUi;
        PluginInterface.UiBuilder.OpenConfigUi += this.OpenMainUi;
    }

    public string Name => "PF Watcher";

    public void Dispose()
    {
        PartyFinderGui.ReceiveListing -= this.OnReceiveListing;
        PluginInterface.UiBuilder.Draw -= this.DrawUi;
        PluginInterface.UiBuilder.OpenMainUi -= this.OpenMainUi;
        PluginInterface.UiBuilder.OpenConfigUi -= this.OpenMainUi;
        CommandManager.RemoveHandler(CommandName);
    }

    private void OnCommand(string command, string args)
    {
        this.OpenMainUi();
    }

    private void OpenMainUi()
    {
        this.visible = true;
    }

    private void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        var snapshot = ListingSnapshot.FromListing(listing, DateTimeOffset.Now);

        lock (this.listingLock)
        {
            if (!this.listingsById.ContainsKey(snapshot.Id))
            {
                this.listingOrder.Insert(0, snapshot.Id);
            }

            this.listingsById[snapshot.Id] = snapshot;

            while (this.listingOrder.Count > MaxListings)
            {
                var oldId = this.listingOrder[^1];
                this.listingOrder.RemoveAt(this.listingOrder.Count - 1);
                this.listingsById.Remove(oldId);
            }
        }
    }

    private void DrawUi()
    {
        if (!this.visible)
        {
            return;
        }

        ImGui.SetNextWindowSize(new Vector2(980, 620), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("PF Watcher", ref this.visible))
        {
            ImGui.End();
            return;
        }

        this.DrawToolbar();
        ImGui.Separator();

        var available = ImGui.GetContentRegionAvail();
        var leftWidth = MathF.Max(360f, available.X * 0.52f);

        if (ImGui.BeginChild("listings", new Vector2(leftWidth, 0), true))
        {
            this.DrawListingList();
        }

        ImGui.EndChild();
        ImGui.SameLine();

        if (ImGui.BeginChild("details", new Vector2(0, 0), true))
        {
            this.DrawDetails();
        }

        ImGui.EndChild();
        ImGui.End();
    }

    private void DrawToolbar()
    {
        if (ImGui.Button("Request PF Update"))
        {
            this.RequestListingsUpdate();
        }

        ImGui.SameLine();
        if (ImGui.Button("Capture Current PF Detail"))
        {
            this.CaptureCurrentDetail();
        }

        ImGui.SameLine();
        if (ImGui.Button("Clear"))
        {
            lock (this.listingLock)
            {
                this.listingsById.Clear();
                this.listingOrder.Clear();
            }

            this.selectedListingId = null;
            this.selectedDetail = null;
            this.status = "Cleared cached listings.";
        }

        ImGui.TextDisabled(this.status);
    }

    private void DrawListingList()
    {
        ListingSnapshot[] snapshots;
        lock (this.listingLock)
        {
            snapshots = this.listingOrder
                .Select(id => this.listingsById[id])
                .ToArray();
        }

        ImGui.Text($"Cached listings: {snapshots.Length}");
        ImGui.TextDisabled("Click a listing here to open/capture its detail.");
        ImGui.Separator();

        if (snapshots.Length == 0)
        {
            ImGui.TextWrapped("No listings received yet. Open Party Finder in game, choose a category, then press Request PF Update or refresh in the game UI.");
            return;
        }

        foreach (var listing in snapshots)
        {
            ImGui.PushID(listing.Id.ToString());
            var selected = this.selectedListingId == listing.Id;
            var title = $"{listing.SlotsFilled}/{listing.TotalSlots} {listing.DutyName} - {listing.LeaderName}@{listing.HomeWorldName}";

            if (ImGui.Selectable(title, selected))
            {
                this.SelectListing(listing.Id);
            }

            ImGui.TextDisabled($"{listing.Category} | id {listing.Id} | cid {listing.LeaderContentId}");
            if (!string.IsNullOrWhiteSpace(listing.Description))
            {
                ImGui.TextWrapped(listing.Description);
            }

            ImGui.Separator();
            ImGui.PopID();
        }
    }

    private void DrawDetails()
    {
        if (this.selectedListingId is null)
        {
            ImGui.TextWrapped("Select a listing on the left, or click a listing in the native Party Finder detail view and press Capture Current PF Detail.");
            return;
        }

        var selectedListing = this.GetListing(this.selectedListingId.Value);
        if (selectedListing is not null)
        {
            ImGui.Text(selectedListing.DutyName);
            ImGui.TextDisabled($"{selectedListing.LeaderName}@{selectedListing.HomeWorldName} | listing {selectedListing.Id}");
            ImGui.TextWrapped(selectedListing.Description);
            ImGui.Separator();
        }

        if (ImGui.Button("Refresh Selected Detail"))
        {
            this.RefreshSelectedDetail();
        }

        ImGui.SameLine();
        if (ImGui.Button("Open In Native PF"))
        {
            this.OpenSelectedInNativePf();
        }

        ImGui.Spacing();

        if (this.selectedDetail is null)
        {
            ImGui.TextWrapped("No agent detail captured yet. Open the listing detail in Party Finder, then press Refresh Selected Detail or Capture Current PF Detail.");
            return;
        }

        var detail = this.selectedDetail;
        ImGui.Text($"Agent listing id: {detail.ListingId}");
        ImGui.Text($"Leader: {detail.LeaderName} ({detail.LeaderContentId})");
        ImGui.Text($"Slots: {detail.SlotsFilled}/{detail.TotalSlots}");
        ImGui.TextDisabled($"Captured: {detail.CapturedAt:HH:mm:ss}");
        ImGui.Separator();

        ImGui.Text("Members");
        if (detail.Members.Count == 0)
        {
            ImGui.TextWrapped("No member content IDs were present in the captured detail. This can happen before the native detail data is loaded, or if the client no longer exposes this data.");
            return;
        }

        foreach (var member in detail.Members)
        {
            var name = string.IsNullOrWhiteSpace(member.Name) ? "(name not cached)" : member.Name;
            ImGui.BulletText($"Slot {member.Slot + 1}: {name} | content id {member.ContentId} | job {member.JobId} | slot flags 0x{member.SlotFlags:X}");
        }
    }

    private ListingSnapshot? GetListing(ulong id)
    {
        lock (this.listingLock)
        {
            return this.listingsById.TryGetValue(id, out var listing) ? listing : null;
        }
    }

    private void SelectListing(ulong id)
    {
        this.selectedListingId = id;
        this.status = $"Selected listing {id}.";
        this.OpenSelectedInNativePf();
        this.RefreshSelectedDetail();
    }

    private unsafe void RequestListingsUpdate()
    {
        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            this.status = "Party Finder agent is not available.";
            return;
        }

        this.status = agent->RequestListingsUpdate()
            ? "Requested Party Finder listing update."
            : "Game rejected the Party Finder listing update request.";
    }

    private unsafe void OpenSelectedInNativePf()
    {
        if (this.selectedListingId is null)
        {
            this.status = "No listing selected.";
            return;
        }

        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            this.status = "Party Finder agent is not available.";
            return;
        }

        this.status = agent->OpenListing(this.selectedListingId.Value)
            ? $"Opened listing {this.selectedListingId.Value} in native Party Finder."
            : $"Could not open listing {this.selectedListingId.Value}.";
    }

    private void RefreshSelectedDetail()
    {
        if (this.selectedListingId is null)
        {
            this.status = "No listing selected.";
            return;
        }

        this.selectedDetail = this.TryReadAgentDetail(this.selectedListingId.Value);
        this.status = this.selectedDetail is null
            ? "Selected listing detail is not loaded in the PF agent yet."
            : $"Captured selected listing detail with {this.selectedDetail.Members.Count} member content IDs.";
    }

    private unsafe void CaptureCurrentDetail()
    {
        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            this.status = "Party Finder agent is not available.";
            return;
        }

        var currentId = agent->LastViewedListing.ListingId;
        if (currentId == 0)
        {
            this.status = "No native Party Finder detail is currently loaded.";
            return;
        }

        this.selectedListingId = currentId;
        this.selectedDetail = this.ReadDetail(agent->LastViewedListing, DateTimeOffset.Now);
        this.status = $"Captured native detail for listing {currentId} with {this.selectedDetail.Members.Count} member content IDs.";
    }

    private unsafe DetailSnapshot? TryReadAgentDetail(ulong listingId)
    {
        var agent = AgentLookingForGroup.Instance();
        if (agent == null)
        {
            return null;
        }

        var detail = agent->LastViewedListing;
        if (detail.ListingId != listingId)
        {
            return null;
        }

        return this.ReadDetail(detail, DateTimeOffset.Now);
    }

    private unsafe DetailSnapshot ReadDetail(AgentLookingForGroup.Detailed detail, DateTimeOffset capturedAt)
    {
        var members = new List<MemberSnapshot>();
        var memberIds = detail.MemberContentIds;
        var jobs = detail.Jobs;
        var slotFlags = detail.SlotFlags;

        for (var i = 0; i < memberIds.Length; i++)
        {
            var contentId = memberIds[i];
            if (contentId == 0)
            {
                continue;
            }

            members.Add(new MemberSnapshot(
                i,
                contentId,
                this.ResolveCachedName(contentId),
                i < jobs.Length ? jobs[i] : (byte)0,
                i < slotFlags.Length ? slotFlags[i] : 0));
        }

        return new DetailSnapshot(
            detail.ListingId,
            detail.LeaderContentId,
            detail.LeaderString,
            detail.TotalSlots,
            detail.SlotsFilled,
            members,
            capturedAt);
    }

    private unsafe string ResolveCachedName(ulong contentId)
    {
        if (contentId == 0)
        {
            return string.Empty;
        }

        try
        {
            var cache = NameCache.Instance();
            if (cache == null)
            {
                return string.Empty;
            }

            return cache->GetNameByContentId(contentId).ToString();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not resolve content id {ContentId}", contentId);
            return string.Empty;
        }
    }

    private sealed record ListingSnapshot(
        ulong Id,
        ulong LeaderContentId,
        string LeaderName,
        string Description,
        string HomeWorldName,
        string CurrentWorldName,
        string DutyName,
        DutyCategory Category,
        byte SlotsFilled,
        byte TotalSlots,
        DateTimeOffset SeenAt)
    {
        public static ListingSnapshot FromListing(IPartyFinderListing listing, DateTimeOffset seenAt)
        {
            var totalSlots = checked((byte)(listing.SlotsFilled + listing.SlotsAvailable));

            return new ListingSnapshot(
                listing.Id,
                listing.ContentId,
                Text(listing.Name),
                Text(listing.Description),
                WorldName(listing.HomeWorld),
                WorldName(listing.CurrentWorld),
                FormatDutyName(listing.Duty, listing.RawDuty),
                listing.Category,
                listing.SlotsFilled,
                totalSlots,
                seenAt);
        }

        private static string Text(SeString value)
        {
            return value.TextValue;
        }

        private static string WorldName(RowRef<World> world)
        {
            try
            {
                return world.RowId == 0 ? "-" : world.Value.Name.ExtractText();
            }
            catch
            {
                return world.RowId == 0 ? "-" : world.RowId.ToString();
            }
        }

        private static string FormatDutyName(RowRef<ContentFinderCondition> duty, ushort rawDuty)
        {
            try
            {
                return duty.RowId == 0 ? $"Duty {rawDuty}" : duty.Value.Name.ExtractText();
            }
            catch
            {
                return rawDuty == 0 ? "No duty" : $"Duty {rawDuty}";
            }
        }
    }

    private sealed record DetailSnapshot(
        ulong ListingId,
        ulong LeaderContentId,
        string LeaderName,
        byte TotalSlots,
        byte SlotsFilled,
        IReadOnlyList<MemberSnapshot> Members,
        DateTimeOffset CapturedAt);

    private sealed record MemberSnapshot(int Slot, ulong ContentId, string Name, byte JobId, ulong SlotFlags);
}
