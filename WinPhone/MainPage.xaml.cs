using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.System;
namespace BlueBerry
{
    public sealed class ItemVM
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public BitmapImage Art { get; set; }
        public object Tag { get; set; }              // Track, DZAlbum, DZArtist, Playlist
        public Guid? EntryId { get; set; }           // set for rows inside a playlist
        public static BitmapImage Img(string url) { if (string.IsNullOrEmpty(url)) return null; try { return new BitmapImage(new Uri(url)) { DecodePixelWidth = 120 }; } catch { return null; } }
        public static ItemVM Of(Track t, Guid? entry = null) { return new ItemVM { Title = t.Title, Subtitle = t.Artist + (t.Album.Length > 0 ? " \u00B7 " + t.Album : ""), Art = Img(t.Cover), Tag = t, EntryId = entry }; }
    }

    public sealed partial class MainPage : Page
    {
        DZResults results = new DZResults(); string kind = "songs";
        List<Track> detailTracks = new List<Track>(); Playlist detailPlaylist; Guid? detailPlaylistId; string detailKind;
        List<Track> homeTracks = new List<Track>();
        DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        bool settingToggle;

        public MainPage()
        {
            InitializeComponent();
            PlayerService.I.Init(Dispatcher);
            PlayerService.I.Changed += () => RefreshPlayer();
            Library.I.Changed += () => { var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { RefreshPlaylists(); RefreshDetailIfPlaylist(); }); };
            SyncEngine.I.Changed += () => { var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { RefreshSyncInfo(); }); };
            SyncEngine.I.Alert += async (t, m) => { await Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () => { await new ContentDialog { Title = t, Content = m, CloseButtonText = "OK" }.ShowAsync(); }); };
            Account.I.Changed += () => { var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => RefreshAccount()); };
            timer.Tick += (s, e) => UpdateProgress(); timer.Start();
            SystemNavigationManager.GetForCurrentView().BackRequested += (s, e) => { if (DetailGrid.Visibility == Visibility.Visible) { CloseDetail(); e.Handled = true; } };
            Window.Current.VisibilityChanged += (s, e) => { if (e.Visible && SyncEngine.I.IsActive) { var _ = SyncEngine.I.SyncNow(); } };
            Loaded += async (s, e) =>
            {
                settingMix = true; MixToggle.IsOn = PlayerService.MixEnabled; settingMix = false;
                RefreshAccount(); RefreshPlaylists();
                if (SyncEngine.I.IsActive) { var _ = SyncEngine.I.SyncNow(); }
                try { var c = await Deezer.Chart(); homeTracks = c.Songs; HomeList.ItemsSource = c.Songs.Select(t => ItemVM.Of(t)).ToList(); }
                catch { HomeList.ItemsSource = new List<ItemVM> { new ItemVM { Title = "Couldn\u2019t load charts", Subtitle = "Check your connection and reopen the app." } }; }
                HomeRing.IsActive = false;
            };
        }

        // ---------- lists ----------
        void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Tabs.SelectedIndex == 2 && SyncEngine.I.IsActive) { var _ = SyncEngine.I.SyncNow(); }
        }

        async void Search_KeyDown(object sender, Windows.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key != VirtualKey.Enter || SearchBox.Text.Trim().Length == 0) return;
            SearchRing.IsActive = true;
            try { results = await Deezer.Search(SearchBox.Text.Trim()); ShowResults(); }
            catch { SearchList.ItemsSource = new List<ItemVM> { new ItemVM { Title = "Search failed", Subtitle = "Check your connection." } }; }
            SearchRing.IsActive = false;
        }
        void Kind_Click(object sender, RoutedEventArgs e) { kind = (string)((Button)sender).Tag; ShowResults(); }
        void ShowResults()
        {
            if (kind == "songs") SearchList.ItemsSource = results.Songs.Select(t => ItemVM.Of(t)).ToList();
            else if (kind == "albums") SearchList.ItemsSource = results.Albums.Select(a => new ItemVM { Title = a.Title, Subtitle = a.Artist, Art = ItemVM.Img(a.Cover), Tag = a }).ToList();
            else SearchList.ItemsSource = results.Artists.Select(a => new ItemVM { Title = a.Name, Subtitle = "Artist", Art = ItemVM.Img(a.Picture), Tag = a }).ToList();
        }

        void RefreshPlaylists()
        {
            PlaylistList.ItemsSource = Library.I.Playlists.Select(p => new ItemVM { Title = p.Name, Subtitle = p.DisplayCount + (p.DisplayCount == 1 ? " song" : " songs") + (p.Linked ? " \u00B7 synced" : ""), Tag = p }).ToList();
            RefreshSyncInfo();
        }
        void RefreshSyncInfo()
        {
            var s = SyncEngine.I;
            if (!Account.I.IsSignedIn) SyncLine.Text = "Sign in (Account tab) to sync playlists across devices.";
            else if (!s.WantsSync) SyncLine.Text = "Sync is off. Turn on \u201CShare across devices\u201D in the Account tab.";
            else SyncLine.Text = (s.Busy ? "Syncing\u2026 " : "") + (s.LastError != null ? s.LastError : (s.LastSync.HasValue ? "Synced " + s.LastSync.Value.ToLocalTime().ToString("t") : "")) + (s.Pending > 0 ? " \u00B7 " + s.Pending + " waiting" : "");
            SyncUsage.Text = s.Used + " of " + s.MaxSongs + " songs used \u00B7 " + s.PlaylistCount + " playlists on the server" + (s.WaitingForRoom > 0 ? " \u00B7 " + s.WaitingForRoom + " songs waiting for room" : "");
            SyncError.Text = s.LastError ?? "";
        }

        // ---------- taps ----------
        async void Item_Click(object sender, ItemClickEventArgs e)
        {
            var vm = e.ClickedItem as ItemVM; if (vm == null || vm.Tag == null) return;
            if (vm.Tag is Track)
            {
                var list = (ListView)sender; var all = list.Items.OfType<ItemVM>().Where(x => x.Tag is Track).ToList();
                PlayerService.I.PlayList(all.Select(x => (Track)x.Tag).ToList(), all.IndexOf(vm));
            }
            else if (vm.Tag is DZAlbum) { var a = (DZAlbum)vm.Tag; await OpenDetail(a.Title, "album", () => Deezer.AlbumTracks(a.Id)); }
            else if (vm.Tag is DZArtist) { var a = (DZArtist)vm.Tag; await OpenDetail(a.Name, "artist", () => Deezer.ArtistTop(a.Id)); }
            else if (vm.Tag is Playlist) await OpenPlaylist(((Playlist)vm.Tag).Id);
        }

        async Task OpenDetail(string title, string k, Func<Task<List<Track>>> load)
        {
            detailKind = k; detailPlaylistId = null; DetailTitle.Text = title; DetailMore.Visibility = Visibility.Collapsed;
            DetailList.ItemsSource = null; DetailGrid.Visibility = Visibility.Visible; DetailRing.IsActive = true; SetBack(true);
            try { detailTracks = await load(); DetailList.ItemsSource = detailTracks.Select(t => ItemVM.Of(t)).ToList(); } catch { DetailList.ItemsSource = new List<ItemVM> { new ItemVM { Title = "Couldn\u2019t load", Subtitle = "Check your connection." } }; }
            DetailRing.IsActive = false;
        }
        async Task OpenPlaylist(Guid id)
        {
            detailKind = "playlist"; detailPlaylistId = id; DetailMore.Visibility = Visibility.Visible; DetailGrid.Visibility = Visibility.Visible; SetBack(true);
            RefreshDetailIfPlaylist();
            if (SyncEngine.I.IsActive) { DetailRing.IsActive = true; await SyncEngine.I.PullPlaylist(id); DetailRing.IsActive = false; RefreshDetailIfPlaylist(); }
        }
        void RefreshDetailIfPlaylist()
        {
            if (detailKind != "playlist" || !detailPlaylistId.HasValue || DetailGrid.Visibility != Visibility.Visible) return;
            detailPlaylist = Library.I.Find(detailPlaylistId.Value);
            if (detailPlaylist == null) { CloseDetail(); return; }
            DetailTitle.Text = detailPlaylist.Name;
            var rows = new List<ItemVM>(); detailTracks = new List<Track>();
            foreach (var e in detailPlaylist.Live())
            {
                var t = OnlineStore.Lookup(e.TrackId);
                if (t == null) { rows.Add(new ItemVM { Title = "Loading\u2026", Subtitle = "", EntryId = e.Id }); continue; }
                rows.Add(ItemVM.Of(t, e.Id)); detailTracks.Add(t);
            }
            DetailList.ItemsSource = rows;
        }
        void CloseDetail() { DetailGrid.Visibility = Visibility.Collapsed; detailKind = null; SetBack(false); }
        void CloseDetail_Click(object sender, RoutedEventArgs e) { CloseDetail(); }
        void SetBack(bool on) { SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = on ? AppViewBackButtonVisibility.Visible : AppViewBackButtonVisibility.Collapsed; }
        void PlayAll_Click(object sender, RoutedEventArgs e) { if (detailTracks.Count > 0) PlayerService.I.PlayList(detailTracks, 0); }

        // ---------- menus ----------
        void More_Click(object sender, RoutedEventArgs e)
        {
            var b = (Button)sender; var vm = b.Tag as ItemVM; if (vm == null) return; var m = new MenuFlyout();
            if (vm.Tag is Track)
            {
                var t = (Track)vm.Tag;
                var next = new MenuFlyoutItem { Text = "Play next" }; next.Click += (s, a) => PlayerService.I.PlayNext(t); m.Items.Add(next);
                var sub = new MenuFlyoutSubItem { Text = "Add to playlist" };
                foreach (var p in Library.I.Playlists.ToList()) { var pid = p.Id; var it = new MenuFlyoutItem { Text = p.Name }; it.Click += async (s, a) => await AddTo(t, pid); sub.Items.Add(it); }
                var np = new MenuFlyoutItem { Text = "New playlist\u2026" }; np.Click += async (s, a) => { var p = await AskNewPlaylist(); if (p != null) await AddTo(t, p.Id); }; sub.Items.Add(np);
                m.Items.Add(sub);
                if (vm.EntryId.HasValue && detailPlaylistId.HasValue)
                {
                    var rm = new MenuFlyoutItem { Text = "Remove from playlist" }; var eid = vm.EntryId.Value;
                    rm.Click += (s, a) => Library.I.RemoveEntries(new HashSet<Guid> { eid }, detailPlaylistId.Value); m.Items.Add(rm);
                }
            }
            else if (vm.Tag is Playlist) AddPlaylistItems(m, (Playlist)vm.Tag);
            else if (vm.EntryId.HasValue && detailPlaylistId.HasValue)
            {
                var rm = new MenuFlyoutItem { Text = "Remove from playlist" }; var eid = vm.EntryId.Value;
                rm.Click += (s, a) => Library.I.RemoveEntries(new HashSet<Guid> { eid }, detailPlaylistId.Value); m.Items.Add(rm);
            }
            else return;
            m.ShowAt(b);
        }
        void DetailMore_Click(object sender, RoutedEventArgs e) { if (detailPlaylist == null) return; var m = new MenuFlyout(); AddPlaylistItems(m, detailPlaylist); m.ShowAt((FrameworkElement)sender); }
        void AddPlaylistItems(MenuFlyout m, Playlist p)
        {
            var id = p.Id;
            var rn = new MenuFlyoutItem { Text = "Rename" }; rn.Click += async (s, a) => await RenamePlaylist(id); m.Items.Add(rn);
            var dl = new MenuFlyoutItem { Text = "Delete" }; dl.Click += (s, a) => { Library.I.Delete(id); if (detailPlaylistId == id) CloseDetail(); }; m.Items.Add(dl);
        }
        async Task AddTo(Track t, Guid pid)
        {
            var msg = Library.I.Add(t, pid);
            if (msg != null) await new ContentDialog { Title = "Library Full", Content = msg, CloseButtonText = "OK" }.ShowAsync();
        }
        async Task<string> AskName(string title, string initial)
        {
            var box = new TextBox { Text = initial, PlaceholderText = "Playlist name" };
            var d = new ContentDialog { Title = title, Content = box, PrimaryButtonText = "OK", CloseButtonText = "Cancel" };
            return await d.ShowAsync() == ContentDialogResult.Primary ? box.Text : null;
        }
        async Task<Playlist> AskNewPlaylist()
        {
            var name = await AskName("New playlist", ""); if (name == null) return null;
            try { return Library.I.Create(name); } catch (PlaylistException ex) { await new ContentDialog { Title = "Playlist", Content = ex.Message, CloseButtonText = "OK" }.ShowAsync(); return null; }
        }
        async void NewPlaylist_Click(object sender, RoutedEventArgs e) { await AskNewPlaylist(); }
        async Task RenamePlaylist(Guid id)
        {
            var p = Library.I.Find(id); if (p == null) return; var name = await AskName("Rename playlist", p.Name); if (name == null) return;
            try { Library.I.Rename(id, name); } catch (PlaylistException ex) { await new ContentDialog { Title = "Playlist", Content = ex.Message, CloseButtonText = "OK" }.ShowAsync(); }
        }

        // ---------- account ----------
        void RefreshAccount()
        {
            bool inn = Account.I.IsSignedIn;
            SignedOutPanel.Visibility = inn ? Visibility.Collapsed : Visibility.Visible; SignedInPanel.Visibility = inn ? Visibility.Visible : Visibility.Collapsed;
            WhoName.Text = Account.I.Name.Length > 0 ? Account.I.Name : "Signed in"; WhoEmail.Text = Account.I.Email;
            settingToggle = true; SyncToggle.IsOn = SyncEngine.I.WantsSync; settingToggle = false;
            RefreshSyncInfo(); RefreshPlaylists();
        }
        async Task Auth(Func<Task> work)
        {
            AuthError.Text = ""; AuthRing.IsActive = true;
            try { await work(); } catch (BackendException ex) { AuthError.Text = ex.Message; } catch (Exception ex) { AuthError.Text = ex.Message; }
            AuthRing.IsActive = false;
        }
        async void SignIn_Click(object sender, RoutedEventArgs e)
        {
            await Auth(async () => { await Account.I.SignIn(EmailBox.Text.Trim(), PassBox.Password); PassBox.Password = ""; });
        }
        async void SignUp_Click(object sender, RoutedEventArgs e)
        {
            if (!BirthPicker.Date.HasValue || NameBox.Text.Trim().Length == 0) { AuthError.Text = "Enter your name and birthday to create an account."; return; }
            await Auth(async () =>
            {
                bool inn = await Account.I.SignUp(EmailBox.Text.Trim(), PassBox.Password, NameBox.Text.Trim(), BirthPicker.Date.Value.DateTime);
                if (!inn) AuthError.Text = "Account created. Confirm your email, then sign in.";
            });
        }
        async void SignOut_Click(object sender, RoutedEventArgs e) { await Account.I.SignOut(); }
        async void SyncToggle_Toggled(object sender, RoutedEventArgs e) { if (!settingToggle) await SyncEngine.I.SetEnabled(SyncToggle.IsOn); }
        async void SyncNow_Click(object sender, RoutedEventArgs e) { await SyncEngine.I.SyncNow(); }

        // ---------- player ----------
        void RefreshPlayer()
        {
            var _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                var p = PlayerService.I; var t = p.Current; MixLine.Text = p.MixStatus ?? "";
                MiniPlayer.Visibility = t == null ? Visibility.Collapsed : Visibility.Visible; if (t == null) return;
                NowTitle.Text = t.Title; NowSub.Text = p.Error ?? (p.IsLoading ? "Loading\u2026" : t.Artist + (string.IsNullOrEmpty(p.MixStatus) ? "" : "\n" + p.MixStatus));
                PlayBtn.Content = p.IsPlaying ? "\uE769" : "\uE768";
            });
        }
        void UpdateProgress() { var p = PlayerService.I; p.Tick(); if (p.Current != null && p.Length.TotalSeconds > 0) NowProgress.Value = p.Position.TotalSeconds / p.Length.TotalSeconds; else NowProgress.Value = 0; }
        void MixToggle_Toggled(object sender, RoutedEventArgs e) { if (!settingMix) PlayerService.MixEnabled = MixToggle.IsOn; }
        bool settingMix;
        void Play_Click(object sender, RoutedEventArgs e) { PlayerService.I.Toggle(); }
        void Next_Click(object sender, RoutedEventArgs e) { PlayerService.I.Next(); }
        void Prev_Click(object sender, RoutedEventArgs e) { PlayerService.I.Prev(); }
    }
}
