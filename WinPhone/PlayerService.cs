using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.UI.Core;
using Windows.UI.Xaml;
namespace BlueBerry
{
    /// Plays online songs: looks up the stream, plays it through MediaPlayer (lock screen / volume keys work), moves on to the next song.
    public sealed partial class PlayerService
    {
        public static readonly PlayerService I = new PlayerService();
        readonly MediaPlayer mp = new MediaPlayer();
        List<Track> queue = new List<Track>(); int idx = -1; CancellationTokenSource cts;
        readonly Dictionary<string, Task<YtStream>> pre = new Dictionary<string, Task<YtStream>>();
        public event Action Changed;
        public Track Current { get { return idx >= 0 && idx < queue.Count ? queue[idx] : null; } }
        public bool IsLoading; public string Error;
        public bool IsPlaying { get { return mp.PlaybackSession.PlaybackState == MediaPlaybackState.Playing || mp.PlaybackSession.PlaybackState == MediaPlaybackState.Buffering; } }
        public TimeSpan Position { get { return MixOn ? TimeSpan.FromSeconds(MixPosition()) : mp.PlaybackSession.Position; } }
        public TimeSpan Length { get { return MixOn ? TimeSpan.FromSeconds(MixLength()) : mp.PlaybackSession.NaturalDuration; } }
        CoreDispatcher dispatcher;

        PlayerService() { }
        public void Init(CoreDispatcher d)
        {
            dispatcher = d;
            mp.AudioCategory = MediaPlayerAudioCategory.Media;
            mp.CommandManager.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
            mp.CommandManager.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
            mp.CommandManager.NextReceived += (s, e) => { e.Handled = true; var _ = Run(() => Next()); };
            mp.CommandManager.PreviousReceived += (s, e) => { e.Handled = true; var _ = Run(() => Prev()); };
            mp.MediaEnded += (s, e) => { var _ = Run(() => Next()); };
            mp.MediaFailed += (s, e) => { Error = "Can't play this song (" + e.Error + ": " + e.ErrorMessage + " 0x" + ((uint)e.ExtendedErrorCode.HResult).ToString("X8") + ")"; IsLoading = false; var _ = Run(() => { Raise(); }); };
            mp.PlaybackSession.PlaybackStateChanged += (s, e) => { var _ = Run(() => Raise()); };
        }
        async Task Run(Action a) { if (dispatcher == null) { a(); return; } await dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => a()); }
        void Raise() { var c = Changed; if (c != null) c(); }

        public void PlayList(List<Track> list, int index) { queue = new List<Track>(list); var _ = Load(index); }
        public void PlayNext(Track t) { if (idx < 0) { queue = new List<Track> { t }; var _ = Load(0); } else { queue.Insert(idx + 1, t); MixTrimAhead(); Raise(); } }
        public void Toggle() { if (IsPlaying) mp.Pause(); else if (mp.Source != null) mp.Play(); else if (Current != null) { var _ = Load(idx); } }
        public void Next() { if (idx + 1 < queue.Count) { var _ = Load(idx + 1); } else { mp.Pause(); Raise(); } }
        public void Prev() { if (Position.TotalSeconds > 4 || idx == 0) { if (MixOn) MixSeek(0); else mp.PlaybackSession.Position = TimeSpan.Zero; } else { var _ = Load(idx - 1); } }
        public void Seek(double seconds) { if (MixOn) MixSeek(seconds); else mp.PlaybackSession.Position = TimeSpan.FromSeconds(seconds); }

        Task<YtStream> Resolved(Track t)
        {
            Task<YtStream> task;
            if (pre.TryGetValue(t.Id, out task) && !(task.IsFaulted || task.IsCanceled)) return task;
            task = Task.Run(() => YouTube.Resolve(t, CancellationToken.None)); pre[t.Id] = task; return task;
        }

        void StartSource(IMediaPlaybackSource src, Track t)
        {
            var item = src as MediaPlaybackItem ?? new MediaPlaybackItem((MediaSource)src);
            var props = item.GetDisplayProperties(); props.Type = MediaPlaybackType.Music; props.MusicProperties.Title = t.Title; props.MusicProperties.Artist = t.Artist; props.MusicProperties.AlbumTitle = t.Album;
            if (!string.IsNullOrEmpty(t.Cover)) props.Thumbnail = Windows.Storage.Streams.RandomAccessStreamReference.CreateFromUri(new Uri(t.Cover));
            item.ApplyDisplayProperties(props);
            mp.Source = item; mp.Play();
        }

        async Task Load(int i)
        {
            if (cts != null) cts.Cancel(); var my = new CancellationTokenSource(); cts = my;
            MixReset(); idx = i; var t = Current; if (t == null) return;
            IsLoading = true; Error = null; mp.Pause(); Raise();
            try
            {
                OnlineStore.Remember(t);
                var info = await Resolved(t);
                if (my.IsCancellationRequested) return;
                StartSource(MediaSource.CreateFromStream(new YtRangeStream(info), info.Mime), t);
                IsLoading = false; Raise();
                if (idx + 1 < queue.Count) { var _ = Resolved(queue[idx + 1]); }   // get the next song ready
                var __ = MixBegin(i, mixSession);                                 // Automix: decode this song and prepare the mix into the next one
            }
            catch (Exception e)
            {
                if (my.IsCancellationRequested) return;
                pre.Remove(t.Id);
                IsLoading = false; Error = e.Message; Raise();
            }
        }
    }
}
