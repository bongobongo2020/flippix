using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FlipPix.ComfyUI.Services;
using FlipPix.Core.Interfaces;
using FlipPix.Core.Models;
using FlipPix.UI.Models;
using FlipPix.UI.Services;
using Application = System.Windows.Application;

namespace FlipPix.UI.ViewModels.Video
{
    /// <summary>
    /// "⛓ FFLF" tab — a story told beat by beat, first frame to last frame. Paste the story beats and pick the
    /// image the story opens on; each beat is rendered through the ErosMax 2-Pass graph (h3-erosmax-2pass.json),
    /// and the last frame of every take becomes the first frame of the next beat, so the beats play on as one shot.
    ///
    /// <para><b>Per beat.</b> <c>&lt;Picture 1&gt;</c> is the frame the beat starts on — anchored at frame 0 of
    /// both passes (MiniMaxH3AddGuide) as well as sent as a reference — and, from beat 2 on, the initial image is
    /// <c>&lt;Picture 2&gt;</c> so the characters keep the look they started with. The model and LoRA default to
    /// 10Eros Max Singularity V2 PRISM2 PikaFlex with the DMAD 4-step LoRA at 0.25.</para>
    ///
    /// <para><b>Stop and carry on.</b> A finished beat stays finished: Generate continues from the first beat
    /// without a take. ↻ on a beat renders it again with a new seed, and every beat after it again from there,
    /// because they started on its last frame. Editing a beat's text does the same to it and the beats after it.
    /// When the last beat lands the takes are joined, the repeated join frame dropped.</para>
    /// </summary>
    public sealed record FflfTabProfile(
        string Name, string Key, string LibraryKey, string AccentColorKey, Func<ComfyUISettings, H3FflfSettings> Settings)
    {
        public static FflfTabProfile Fflf { get; } =
            new("FFLF", "fflf", "fflf-stories", "AccentIndigoColor", s => s.H3Fflf ??= new H3FflfSettings());
    }

    public partial class H3FflfViewModel : VideoProcessingBaseViewModel
    {
        protected readonly IFileDialogService _fileDialogService;
        private readonly LivePreviewFeed _livePreview;
        private CancellationTokenSource? _runCts;
        private bool _loading = true;

        /// <summary>What tells this tab apart from one built on it (🥋 Action): its name, where its stories and
        /// settings live, and the key its queue lease, run folders and outputs are named with.</summary>
        protected FflfTabProfile Profile { get; }

        /// <summary>True while the page is being filled from settings or a story — nothing is saved back.</summary>
        protected bool IsLoading => _loading;
        private string _runFolder = string.Empty;
        private string? _uploadedInitial, _uploadedInitialFor;
        private string _liveBeatLabel = string.Empty;
        private volatile bool _holdingLease;

        // A Redo clicked while the story renders: the beat the run goes back to once the current one stops.
        private int _redoFrom = -1;
        private int _currentBeat = -1;
        private CancellationTokenSource? _beatCts;

        /// <summary>Where each take's last frame is kept — beside the story library, so a story reopened after a
        /// restart (or a temp clean-up) can still carry on from it.</summary>
        private string WorkRoot => Path.Combine(ScenePromptLibrary.FolderFor(Profile.LibraryKey), "frames");

        internal const string WorkflowFileName = MiniMaxI2VViewModel.TwoPassWorkflowFileName;

        public H3FflfViewModel(
            ComfyUIService comfyUIService,
            IAppLogger logger,
            FlipPix.Core.Services.SettingsService settingsService,
            IServiceProvider? serviceProvider,
            WorkflowQueueCoordinator workflowCoordinator,
            IFileDialogService fileDialogService)
            : this(comfyUIService, logger, settingsService, serviceProvider, workflowCoordinator, fileDialogService, FflfTabProfile.Fflf)
        {
        }

        protected H3FflfViewModel(
            ComfyUIService comfyUIService,
            IAppLogger logger,
            FlipPix.Core.Services.SettingsService settingsService,
            IServiceProvider? serviceProvider,
            WorkflowQueueCoordinator workflowCoordinator,
            IFileDialogService fileDialogService,
            FflfTabProfile profile)
            : base(comfyUIService, logger, settingsService, serviceProvider, workflowCoordinator)
        {
            Profile = profile;
            _livePreview = new LivePreviewFeed($"live_preview_{profile.Key}");
            _fileDialogService = fileDialogService;
            _storyLibrary = new ScenePromptLibrary(AddLog, ScenePromptLibrary.FolderFor(profile.LibraryKey));
            _storiesLoad = _storyLibrary.LoadAsync();

            BrowseImageCommand = new RelayCommand(() => _ = BrowseImageAsync(), () => !IsProcessing);
            ClearImageCommand = new RelayCommand(() => InitialImagePath = string.Empty, () => !IsProcessing && HasInitialImage);
            GenerateCommand = new RelayCommand(() => _ = RunAsync(FirstUnfinished()), CanGenerate);
            StopCommand = new RelayCommand(Stop, () => IsProcessing);
            RedoBeatCommand = new RelayCommand<FflfBeat>(b => { if (b != null) _ = RedoAsync(b); }, CanRedo);
            PlayBeatCommand = new RelayCommand<FflfBeat>(b => { if (b?.HasVideo == true) { WatchingLive = false; Show(b.VideoPath); } });
            ShowFrameCommand = new RelayCommand<FflfBeat>(ShowBeat);
            BrowseDialogueCommand = new RelayCommand<FflfBeat>(b => { if (b != null) _ = BrowseDialogueAsync(b); }, b => b != null && !b.IsRendering);
            ClearDialogueCommand = new RelayCommand<FflfBeat>(b => { if (b != null) SetDialogue(b, string.Empty, 0); }, b => b != null && !b.IsRendering && b.HasDialogue);
            ClosePreviewImageCommand = new RelayCommand(() => { PreviewImagePath = string.Empty; if (IsProcessing) WatchingLive = true; });
            PlayJoinedCommand = new RelayCommand(() => { WatchingLive = false; Show(JoinedVideoPath); }, () => HasJoined);
            JoinCommand = new RelayCommand(() => _ = JoinNowAsync(), () => !IsProcessing && Beats.Count(b => b.HasVideo) >= 2);
            StartOverCommand = new RelayCommand(StartOver, () => !IsProcessing && Beats.Any(b => b.State != FflfBeatState.Pending));
            OpenFolderCommand = new RelayCommand(OpenFolder, () => Beats.Any(b => b.HasVideo) || HasJoined);
            RefreshModelsCommand = new RelayCommand(() => _ = LoadModelListsAsync(userAsked: true));
            NewSeedCommand = new RelayCommand(() => BaseSeed = NewSeed());
            ClearLogCommand = new RelayCommand(() => LogOutput = string.Empty);
            ResetModelCommand = new RelayCommand(ResetModel);
            RefineBeatFaceCommand = new RelayCommand<FflfBeat>(b => { if (b != null) _ = RefineBeatFaceNowAsync(b); }, CanRefineBeatFace);
            InitLook();

            var s = settingsService.Settings is { } all ? profile.Settings(all) : new H3FflfSettings();
            _initialImagePath = File.Exists(s.InitialImagePath) ? s.InitialImagePath : string.Empty;
            _beatsText = s.BeatsText ?? string.Empty;
            _styleText = s.StyleText ?? string.Empty;
            _settingText = s.SettingText ?? string.Empty;
            _wardrobeText = s.WardrobeText ?? string.Empty;
            _wardrobeImagePath = File.Exists(s.WardrobeImagePath) ? s.WardrobeImagePath : string.Empty;
            _beatSeconds = Math.Clamp(s.BeatSeconds, 1, 20);
            _selectedAspectRatio = AspectRatioOptions.Contains(s.AspectRatio) ? s.AspectRatio : H3Canvas.AutoAspect;
            _firstPassMegapixels = FirstPassSizes.Any(o => o.Value == s.FirstPassMegapixels) ? s.FirstPassMegapixels : 0.3;
            _finalMegapixels = FinalSizes.Any(o => o.Value == s.FinalMegapixels) ? s.FinalMegapixels : 1.0;
            _previewOnly = s.PreviewOnly;
            _diffusionModel = string.IsNullOrWhiteSpace(s.DiffusionModel) ? H3FflfSettings.DefaultModel : s.DiffusionModel;
            _textEncoder = string.IsNullOrWhiteSpace(s.TextEncoder) ? H3FflfSettings.DefaultTextEncoder : s.TextEncoder;
            _lora = s.Lora ?? string.Empty;
            _loraStrength = Math.Clamp(s.LoraStrength, 0, 2);
            _firstPassSteps = Math.Clamp(s.FirstPassSteps, 1, 60);
            _lockFirstFrame = s.LockFirstFrame;
            _keepInitialReference = s.KeepInitialReference;
            _maxFidelityReferences = s.MaxFidelityReferences;
            _repairHandoffFace = s.RepairHandoffFace;
            _faceRepairStrength = ClampRepairStrength(s.FaceRepairStrength);
            _faceRefine = s.FaceRefine;
            _faceRefineStrength = ClampRefineStrength(s.FaceRefineStrength);
            _joinWhenDone = s.JoinWhenDone;
            _baseSeed = NewSeed();
            OfferModel(_diffusionModel);
            OfferTextEncoder(_textEncoder);
            OfferLora(_lora);
            OnInitialImagePathChanged(_initialImagePath);
            InitBeatWorkflow(s);
            LoadTabSettings(s);
            InitVoice(s);
            InitStoryEngine(s);
            InitCharacterSheets(s);
            InitExtraLoras(s);
            InitRecipes(s);
            _loading = false;

            Beats.CollectionChanged += (_, e) =>
            {
                if (e.OldItems != null) foreach (FflfBeat b in e.OldItems) b.PropertyChanged -= Beat_PropertyChanged;
                if (e.NewItems != null) foreach (FflfBeat b in e.NewItems) { b.PropertyChanged += Beat_PropertyChanged; AdoptVoice(b); }
                OnPropertyChanged(nameof(HasBeats)); OnPropertyChanged(nameof(BeatSummary)); RefreshCommands();
            };
            ReparseBeats();

            _comfyUIService.LivePreviewReceived += OnLivePreviewReceived;
            InitStories();

            AddLog(ReadyMessage);
            _ = LoadModelListsAsync();
        }

        // ── Commands ─────────────────────────────────────────────────────────────────────────────

        public RelayCommand BrowseImageCommand { get; }
        public RelayCommand ClearImageCommand { get; }
        public RelayCommand GenerateCommand { get; }
        public RelayCommand StopCommand { get; }
        public RelayCommand<FflfBeat> RedoBeatCommand { get; }
        public RelayCommand<FflfBeat> PlayBeatCommand { get; }
        public RelayCommand<FflfBeat> ShowFrameCommand { get; }
        public RelayCommand<FflfBeat> BrowseDialogueCommand { get; }
        public RelayCommand<FflfBeat> ClearDialogueCommand { get; }
        public RelayCommand ClosePreviewImageCommand { get; }
        public RelayCommand PlayJoinedCommand { get; }
        public RelayCommand JoinCommand { get; }
        public RelayCommand StartOverCommand { get; }
        public RelayCommand OpenFolderCommand { get; }
        public RelayCommand RefreshModelsCommand { get; }
        public RelayCommand NewSeedCommand { get; }
        public RelayCommand ClearLogCommand { get; }
        public RelayCommand ResetModelCommand { get; }

        protected override void OnCanExecuteChanged()
        {
            base.OnCanExecuteChanged();
            RefreshCommands();
        }

        // ── What a tab built on this one changes ─────────────────────────────────────────────────

        protected virtual string ReadyMessage =>
            "FFLF ready — pick the opening image, paste the story beats (one per paragraph or numbered line), and Generate. " +
            "Each beat starts on the last frame of the one before.";

        /// <summary>Reads the tab's own settings; runs in the constructor, before anything is saved back.</summary>
        protected virtual void LoadTabSettings(H3FflfSettings settings) { }

        /// <summary>Writes the tab's own settings beside the shared ones.</summary>
        protected virtual void SaveTabSettings(H3FflfSettings settings) { }

        /// <summary>Whether a change to this property is written to settings and to the open story.</summary>
        protected virtual bool IsPersistedProperty(string name) => Persisted.Contains(name);

        /// <summary>The text sent for one beat: the beat in MiniMax H3's six-section full-reference format
        /// (<see cref="FflfGraph.ComposeH3Prompt"/>), with the cast read from the opening image's description.</summary>
        protected virtual string ComposeBeatPrompt(FflfBeat beat, int index, int total, bool hasIdentityImage)
        {
            var people = _openingDescriptionFor == OpeningImageKey ? FflfCast.Parse(_openingDescription) : Array.Empty<FflfCastMember>();
            var spoken = beat.HasDialogue && !string.IsNullOrWhiteSpace(beat.LineText) ? beat.LineText : null;
            // PikaFlex sends only the start frame: no <Picture 2> or sheets to point at.
            var pika = UsePikaFlex;
            // Long Form: <Picture 1> is the opening image on every beat (no separate identity picture), the sheets after it.
            // The chain generates its own sound, so the beat's line (Story Engine dialogue, voiced or not) goes in the
            // prompt for H3 to speak — there is no voice file to lock the lips to.
            if (UseLongForm)
                return FflfGraph.ComposeH3Prompt(beat.Text, SecondsFor(beat), StyleText, SettingText, FflfGraph.H3Cast(people, WardrobeText),
                                                 hasIdentityImage: false, index == 0, _runSheets.Select(r => r.Label).ToList(),
                                                 spokenLine: string.IsNullOrWhiteSpace(beat.LineText) ? null : beat.LineText,
                                                 continuesChain: true);
            return FflfGraph.ComposeH3Prompt(beat.Text, SecondsFor(beat), StyleText, SettingText, FflfGraph.H3Cast(people, WardrobeText),
                                             hasIdentityImage && !pika, index == 0, pika ? null : _runSheets.Select(r => r.Label).ToList(), spoken);
        }

        /// <summary>Last word on a beat's render request, after the page's own dials are on it.</summary>
        protected virtual FflfBeatRender CustomizeRender(FflfBeatRender request, int index) => request;

        /// <summary>Runs once per Generate, holding the queue lease, before the first beat.</summary>
        protected virtual Task PrepareRunAsync(CancellationToken ct) => Task.CompletedTask;

        /// <summary>The tab's own part of a saved story, written and read back.</summary>
        protected virtual void SnapshotTabStory(FflfStory story) { }
        protected virtual void ApplyTabStory(FflfStory story) { }

        /// <summary>＋ New: clears what the tab adds to the page.</summary>
        protected virtual void ClearTabStory() { }

        /// <summary>The server's lists have been read; <see cref="ServerLoras"/> is every LoRA it has.</summary>
        protected virtual void OnModelListsLoaded() { }

        protected IReadOnlyList<string> ServerLoras { get; private set; } = Array.Empty<string>();

        /// <summary>↺ Defaults in the model section.</summary>
        protected virtual void ResetModel()
        {
            DiffusionModel = H3FflfSettings.DefaultModel;
            TextEncoder = H3FflfSettings.DefaultTextEncoder;
            Lora = H3FflfSettings.DefaultLora;
            LoraStrength = 0.25;
        }

        /// <summary>The workflow file a beat's graph is built from (under the app folder), or null when the tab
        /// builds its graph without one.</summary>
        protected virtual string? BeatWorkflowFile => WorkflowFileName;

        /// <summary>One beat's API graph.</summary>
        protected virtual System.Text.Json.Nodes.JsonObject BuildBeatGraph(string template, FflfBeatRender request, int index, out int pruned)
        {
            if (!UsePikaFlex) return FflfGraph.Build(template, request, out pruned);
            pruned = 0;
            return BuildPikaFlexGraph(request);
        }

        /// <summary>The graph nodes the take's video and its last frame are read from.</summary>
        protected virtual string VideoOutputNode => UsePikaFlex ? PikaFlexGraph.VideoSaveNode : FflfGraph.VideoSaveNode;
        protected virtual string LastFrameOutputNode => UsePikaFlex ? PikaFlexGraph.LastFrameSaveNode : FflfGraph.LastFrameSaveNode;

        /// <summary>The model line of the run's first log entry.</summary>
        protected virtual string DescribeModel() => UsePikaFlex
            ? $"PikaFlex + ReDiverse: {PikaFiles().DiffusionModel} + {PikaFiles().PikaLora} @ {PikaLoraStrength:0.##} (ReDiverse: {PikaFiles().RediverseLora} @ {RediverseStrength:0.##}), " +
              $"text encoder {Path.GetFileName(TextEncoder)}" +
              string.Concat(ActiveExtraLoras().Select(l => $" + {Path.GetFileName(l.Name)} @ {l.Strength:0.##}"))
            : $"Model {Path.GetFileName(DiffusionModel)}, text encoder {Path.GetFileName(TextEncoder)}" +
            (Lora.Length > 0 && LoraStrength > 0 ? $" + {Path.GetFileName(Lora)} @ {LoraStrength:0.##}" : string.Empty) +
            string.Concat(ActiveExtraLoras().Select(l => $" + {Path.GetFileName(l.Name)} @ {l.Strength:0.##}"));

        protected virtual void RefreshCommands() => OnUi(() =>
        {
            BrowseImageCommand?.NotifyCanExecuteChanged();
            ClearImageCommand?.NotifyCanExecuteChanged();
            GenerateCommand?.NotifyCanExecuteChanged();
            StopCommand?.NotifyCanExecuteChanged();
            RedoBeatCommand?.NotifyCanExecuteChanged();
            RefineBeatFaceCommand?.NotifyCanExecuteChanged();
            BrowseDialogueCommand?.NotifyCanExecuteChanged();
            ClearDialogueCommand?.NotifyCanExecuteChanged();
            RefreshVoiceCommands();
            RefreshEngineCommands();
            PlayJoinedCommand?.NotifyCanExecuteChanged();
            JoinCommand?.NotifyCanExecuteChanged();
            StartOverCommand?.NotifyCanExecuteChanged();
            OpenFolderCommand?.NotifyCanExecuteChanged();
            RefreshExtraLoraCommands();
            RefreshRecipeCommands();
            RefreshLookCommands();
            OpenStoriesCommand?.NotifyCanExecuteChanged();
            NewStoryCommand?.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ReadyHint));
            OnPropertyChanged(nameof(GenerateLabel));
        });

        // ── Opening image ────────────────────────────────────────────────────────────────────────

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasInitialImage), nameof(InitialImageName), nameof(CanvasSummary))]
        private string _initialImagePath = string.Empty;

        public bool HasInitialImage => !string.IsNullOrEmpty(InitialImagePath) && File.Exists(InitialImagePath);
        public string InitialImageName => HasInitialImage ? Path.GetFileName(InitialImagePath) : "Click to pick the image the story opens on";

        private System.Windows.Media.Imaging.BitmapImage? _initialThumbnail;
        public System.Windows.Media.Imaging.BitmapImage? InitialThumbnail => _initialThumbnail;

        partial void OnInitialImagePathChanged(string value)
        {
            _initialThumbnail = null;
            OnPropertyChanged(nameof(InitialThumbnail));
            AsyncThumbnail.Load(value, 480, 0, bitmap =>
            {
                if (InitialImagePath != value) return;
                _initialThumbnail = bitmap;
                OnPropertyChanged(nameof(InitialThumbnail));
            });
            OnPropertyChanged(nameof(CharacterSheetsHint));
            if (_loading) return;
            // Every beat descends from the opening frame.
            if (Beats.Any(b => b.State != FflfBeatState.Pending))
            {
                ResetFrom(0);
                AddLog("New opening image — every beat will render again from it.");
            }
            RefreshCommands();
        }

        private async Task BrowseImageAsync()
        {
            var start = _settingsService.Settings is { } all ? Profile.Settings(all).LastPhotoFolder : null;
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start))
                start = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            var path = await _fileDialogService.OpenFileDialogAsync("The image the story opens on",
                "Image Files|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All Files|*.*", start, persistKey: $"{Profile.Key}.initial");
            if (path == null) return;
            if (_settingsService.Settings is { } settings)
                Profile.Settings(settings).LastPhotoFolder = Path.GetDirectoryName(path) ?? string.Empty;
            InitialImagePath = path;
            AddLog($"Opening image: {Path.GetFileName(path)}");
        }

        /// <summary>Lets a dropped file be the opening image.</summary>
        public void SetInitialImage(string path)
        {
            if (IsProcessing || !File.Exists(path)) return;
            InitialImagePath = path;
            AddLog($"Opening image: {Path.GetFileName(path)}");
        }

        // ── Dialogue (optional, per beat) ────────────────────────────────────────────────────────

        /// <summary>The longest beat rendered here; dialogue longer than this is cut.</summary>
        public const double MaxBeatSeconds = 20;

        private async Task BrowseDialogueAsync(FflfBeat beat)
        {
            var start = !string.IsNullOrEmpty(beat.DialoguePath) ? Path.GetDirectoryName(beat.DialoguePath) : null;
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start))
                start = Beats.Select(b => Path.GetDirectoryName(b.DialoguePath ?? string.Empty))
                             .FirstOrDefault(d => !string.IsNullOrEmpty(d) && Directory.Exists(d))
                        ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            var path = await _fileDialogService.OpenFileDialogAsync($"Dialogue for {beat.Label}",
                "Audio Files|*.wav;*.mp3;*.flac;*.ogg;*.m4a;*.aac;*.opus|All Files|*.*", start, persistKey: $"{Profile.Key}.dialogue");
            if (path == null || !File.Exists(path)) return;
            var seconds = await Task.Run(() => GetVideoDuration(path));
            SetDialogue(beat, path, seconds);
        }

        /// <summary>Sets (or, with an empty path, clears) a beat's dialogue. A take rendered with other dialogue is
        /// stale: that beat and every one after it render again (queued, during a run).</summary>
        private void SetDialogue(FflfBeat beat, string path, double seconds)
        {
            if (beat.IsRendering) return;
            var index = Beats.IndexOf(beat);
            if (index < 0) return;
            beat.DialoguePath = path;
            beat.DialogueSeconds = path.Length > 0 ? seconds : 0;
            beat.VoicedFor = string.Empty;
            beat.UploadedDialogue = string.Empty;
            beat.UploadedDialogueFor = string.Empty;

            if (path.Length == 0) AddLog($"{beat.Label}: dialogue removed.");
            else
            {
                var length = seconds > 0 ? $"{seconds:0.0} s" : "length unknown";
                AddLog($"{beat.Label}: dialogue {Path.GetFileName(path)} ({length}) — the character speaks it, lips locked to the audio." +
                       (seconds > MaxBeatSeconds ? $" ⚠ Longer than {MaxBeatSeconds:0} s: the beat is cut at {MaxBeatSeconds:0} s." : string.Empty));
            }

            if ((beat.State == FflfBeatState.Done || beat.HasVideo) && beat.RenderedDialogue != beat.DialoguePath)
            {
                if (IsProcessing) { if (CanStartAt(index)) QueueRedo(beat, index); }
                else
                {
                    ResetFrom(index);
                    AddLog($"{beat.Label}'s dialogue changed — it and every beat after it will render again.");
                }
            }
            OnPropertyChanged(nameof(BeatSummary));
            OnPropertyChanged(nameof(GenerateLabel));
            RefreshCommands();
            ScheduleStorySave();
        }

        /// <summary>How long a beat renders: its own <c>[n s]</c> length (⏱ dynamic beat time) or the tab's beat
        /// length, stretched to fit its dialogue.</summary>
        protected double SecondsFor(FflfBeat beat)
        {
            var planned = beat.Seconds > 0 ? beat.Seconds : BeatSeconds;
            return beat.HasDialogue && beat.DialogueSeconds > 0
                ? Math.Min(MaxBeatSeconds, Math.Max(planned, Math.Ceiling((beat.DialogueSeconds + 0.3) * 10) / 10))
                : planned;
        }

        private async Task<string?> UploadDialogueAsync(FflfBeat beat, CancellationToken ct)
        {
            if (!beat.HasDialogue) return null;
            if (beat.UploadedDialogue.Length > 0 && beat.UploadedDialogueFor == beat.DialoguePath) return beat.UploadedDialogue;
            ProcessingStatus = $"{beat.Label}: sending the dialogue to ComfyUI…";
            var name = await _comfyUIService.UploadAudioAsync(beat.DialoguePath, ct);
            if (string.IsNullOrEmpty(name)) throw new InvalidOperationException($"{beat.Label}: the dialogue could not be uploaded.");
            beat.UploadedDialogue = name;
            beat.UploadedDialogueFor = beat.DialoguePath;
            return name;
        }

        // ── Story beats ──────────────────────────────────────────────────────────────────────────

        [ObservableProperty] private string _beatsText = string.Empty;

        /// <summary>Written in front of every beat: style, place, who is who. Optional.</summary>
        [ObservableProperty] private string _styleText = string.Empty;

        public ObservableCollection<FflfBeat> Beats { get; } = new();
        public bool HasBeats => Beats.Count > 0;

        public string BeatSummary
        {
            get
            {
                if (Beats.Count == 0) return "No beats yet — paste them above.";
                var done = Beats.Count(b => b.IsDone);
                var total = Beats.Sum(SecondsFor);
                return $"{Beats.Count} beat{(Beats.Count == 1 ? "" : "s")} · ≈{total:0.#} s in all · {done} rendered";
            }
        }

        partial void OnBeatsTextChanged(string value)
        {
            if (_loading || _syncingBeatText) return;
            // The running story keeps the beats it started with; the edit is read when it stops.
            if (IsProcessing) { _reparsePending = true; return; }
            ReparseBeats();
        }

        private bool _reparsePending;
        private bool _syncingBeatText;

        /// <summary>A beat's text edited on its card: written back into the beats box, and a take rendered from
        /// the old text is dropped — that beat and every one after it render again (queued, during a run).</summary>
        private void Beat_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is FflfBeat voiced) OnBeatVoiceChanged(voiced, e.PropertyName);
            if (e.PropertyName != nameof(FflfBeat.Text) || _loading || _syncingBeatText || sender is not FflfBeat beat) return;
            var index = Beats.IndexOf(beat);
            if (index < 0) return;

            _syncingBeatText = true;
            try
            {
                var clean = System.Text.RegularExpressions.Regex.Replace(beat.Text ?? string.Empty, @"\s+", " ").Trim();
                if (clean.Length == 0)
                {
                    // An emptied card keeps its beat — delete beats in the box above.
                    var parsed = FflfGraph.ParseBeats(BeatsText);
                    beat.Text = index < parsed.Count ? parsed[index].Text : beat.RenderedText;
                    return;
                }
                if (clean != beat.Text) beat.Text = clean;
                BeatsText = string.Join("\n\n", Beats.Select(b =>
                    FflfGraph.SecondsTagFor(b.Seconds) + (b.Title.Length > 0 ? $"{b.Title}: {b.Text}" : b.Text)));
            }
            finally { _syncingBeatText = false; }

            if (beat.State == FflfBeatState.Done || beat.HasVideo)
            {
                if (beat.RenderedText == beat.Text) return;
                if (IsProcessing)
                {
                    if (CanStartAt(index)) QueueRedo(beat, index);
                }
                else
                {
                    ResetFrom(index);
                    AddLog($"{beat.Label} edited — it and every beat after it will render again.");
                }
            }
            OnPropertyChanged(nameof(BeatSummary));
            OnPropertyChanged(nameof(GenerateLabel));
            ScheduleStorySave();
        }

        /// <summary>Reads the beats from the text box. Beats whose text is unchanged keep their takes — up to the
        /// first beat that changed: everything from there on started on a frame that is no longer right.</summary>
        private void ReparseBeats()
        {
            var parsed = FflfGraph.ParseBeats(BeatsText);
            var keep = 0;
            // A beat whose length changed renders again too: its last frame, the next beat's start, moves.
            while (keep < parsed.Count && keep < Beats.Count && Beats[keep].Text == parsed[keep].Text
                   && Beats[keep].Seconds == parsed[keep].Seconds) keep++;

            if (keep < Beats.Count && Beats.Skip(keep).Any(b => b.State == FflfBeatState.Done) && !IsProcessing)
                AddLog($"Beat {keep + 1} changed — it and every beat after it will render again.");

            OnUi(() =>
            {
                // A beat's dialogue stays with its place in the story when its text is rewritten.
                var dialogue = Beats.Select(b => (b.DialoguePath, b.DialogueSeconds, b.LineText, b.TtsEngine, b.TtsVoice, b.VoicedFor)).ToList();
                for (var i = 0; i < keep; i++) Beats[i].Title = parsed[i].Title;
                while (Beats.Count > keep) Beats.RemoveAt(Beats.Count - 1);
                for (var i = keep; i < parsed.Count; i++)
                {
                    var beat = new FflfBeat(i + 1, parsed[i].Title, parsed[i].Text) { Seconds = parsed[i].Seconds };
                    if (i < dialogue.Count)
                    {
                        var d = dialogue[i];
                        beat.DialoguePath = d.DialoguePath; beat.DialogueSeconds = d.DialogueSeconds;
                        beat.LineText = d.LineText; beat.TtsEngine = d.TtsEngine; beat.TtsVoice = d.TtsVoice; beat.VoicedFor = d.VoicedFor;
                    }
                    Beats.Add(beat);
                }
            });
            if (keep < parsed.Count || keep < Beats.Count) JoinedVideoPath = string.Empty;
            OnPropertyChanged(nameof(BeatSummary));
        }

        private void ResetFrom(int index)
        {
            for (var i = Math.Max(0, index); i < Beats.Count; i++)
            {
                Beats[i].Reset();
                Beats[i].Seed = 0;
            }
            JoinedVideoPath = string.Empty;
            OnPropertyChanged(nameof(BeatSummary));
            RefreshCommands();
            ScheduleStorySave();
        }

        private void StartOver()
        {
            ResetFrom(0);
            _runFolder = string.Empty;
            BaseSeed = NewSeed();
            AddLog("Start over — every beat will render again.");
        }

        // ── Render settings ──────────────────────────────────────────────────────────────────────

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(BeatSummary))]
        private double _beatSeconds = 5;

        public IReadOnlyList<string> AspectRatioOptions { get; } =
            new[] { H3Canvas.AutoAspect }.Concat(H3Canvas.AspectRatios.Select(a => a.Option)).ToList();

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanvasSummary))]
        private string _selectedAspectRatio = H3Canvas.AutoAspect;

        /// <summary>Read in the constructor: an override must not depend on the subclass's own fields.</summary>
        public virtual IReadOnlyList<MegapixelOption> FirstPassSizes => MiniMaxI2VViewModel.TwoPassFirstPassSizes;
        public virtual IReadOnlyList<MegapixelOption> FinalSizes => MiniMaxI2VViewModel.TwoPassFinalSizes;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanvasSummary))]
        private double _firstPassMegapixels = 0.3;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanvasSummary))]
        private double _finalMegapixels = 1.0;

        /// <summary>Stop after the first pass: a quick draft of the whole story.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanvasSummary))]
        private bool _previewOnly;

        [ObservableProperty] private int _firstPassSteps = 8;

        [ObservableProperty] private bool _lockFirstFrame = true;
        [ObservableProperty] private bool _keepInitialReference = true;

        /// <summary><c>ref_image_size: max</c> on every beat — see <see cref="FflfBeatRender.MaxFidelityReferences"/>.</summary>
        [ObservableProperty] private bool _maxFidelityReferences = true;

        /// <summary>Before a beat starts on the last frame of the one before, the opening image's face is put back
        /// on that frame — see <see cref="FflfGraph.BuildFaceRepair"/>. Applies to beats rendered from now on.</summary>
        [ObservableProperty] private bool _repairHandoffFace = true;

        [ObservableProperty] private double _faceRepairStrength = FflfGraph.DefaultFaceRepairStrength;

        public IReadOnlyList<MegapixelOption> FaceRepairStrengths { get; } = new[]
        {
            new MegapixelOption(FflfGraph.DefaultFaceRepairStrength, "Full — most likeness"),
            new MegapixelOption(FflfGraph.GentleFaceRepairStrength, "Gentle — keeps the expression closer"),
        };

        private static double ClampRepairStrength(double v) =>
            v > 0 && v < 0.95 ? FflfGraph.GentleFaceRepairStrength : FflfGraph.DefaultFaceRepairStrength;

        [ObservableProperty] private bool _joinWhenDone = true;

        [ObservableProperty] private long _baseSeed;

        /// <summary>The aspect sent to ComfyUI: the picked one, or the opening image's closest match.</summary>
        public string ResolvedAspectRatio
        {
            get
            {
                if (SelectedAspectRatio != H3Canvas.AutoAspect) return SelectedAspectRatio;
                if (!HasInitialImage) return "16:9 (Widescreen)";
                var (w, h) = BitmapLoader.TryReadSize(InitialImagePath);
                return H3Canvas.ClosestAspectRatio(w, h);
            }
        }

        public virtual string CanvasSummary
        {
            get
            {
                if (UsePikaFlex) return PikaCanvasSummary();
                if (UseLongForm) return LongFormCanvasSummary();
                var aspect = ResolvedAspectRatio;
                var (w1, h1) = H3Canvas.Resolve(aspect, FirstPassMegapixels, MiniMaxI2VViewModel.TwoPassResolutionMultiple);
                if (PreviewOnly) return $"{aspect} · draft at {w1}×{h1} (first pass only, no RTX)";
                var (w2, h2) = H3Canvas.Resolve(aspect, FinalMegapixels, MiniMaxI2VViewModel.TwoPassResolutionMultiple);
                return $"{aspect} · {w1}×{h1} first pass → refined at ≈{w2}×{h2} → RTX ×1.2";
            }
        }

        // ── Model and LoRA ───────────────────────────────────────────────────────────────────────

        public ObservableCollection<string> ModelOptions { get; } = new();
        public ObservableCollection<string> LoraOptions { get; } = new() { string.Empty };
        public ObservableCollection<string> TextEncoderOptions { get; } = new();

        [ObservableProperty] private string _diffusionModel = H3FflfSettings.DefaultModel;
        /// <summary>The CLIPLoader file the beats are prompted through (h3-erosmax-2pass.json node 15).</summary>
        [ObservableProperty] private string _textEncoder = H3FflfSettings.DefaultTextEncoder;
        [ObservableProperty] private string _lora = H3FflfSettings.DefaultLora;
        [ObservableProperty] private double _loraStrength = 0.25;

        private void OfferModel(string name)
        {
            if (!string.IsNullOrWhiteSpace(name) && !ModelOptions.Contains(name)) ModelOptions.Add(name);
        }

        protected void OfferTextEncoder(string name)
        {
            if (!string.IsNullOrWhiteSpace(name) && !TextEncoderOptions.Contains(name)) TextEncoderOptions.Add(name);
        }

        private void OfferLora(string name)
        {
            if (!string.IsNullOrWhiteSpace(name) && !LoraOptions.Contains(name)) LoraOptions.Add(name);
        }

        // Waits between tries when the lists come back empty at startup: about two minutes in all.
        private static readonly TimeSpan[] ListRetryDelays =
            { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60) };

        private CancellationTokenSource? _listsCts;

        /// <summary>The server's h3-minimax checkpoints and loras/H3, for the two dropdowns. The client returns
        /// empty lists when ComfyUI does not answer (down, or busy with every other tab's startup requests), so
        /// an empty answer is a failed read: at startup it is tried again a few times, and either way the log
        /// says so instead of leaving the dropdown with only the saved model in it.</summary>
        private async Task LoadModelListsAsync(bool userAsked = false)
        {
            _listsCts?.Cancel();
            var cts = new CancellationTokenSource();
            _listsCts = cts;
            var retries = userAsked ? 0 : ListRetryDelays.Length;
            try
            {
                var http = _comfyUIService.HttpClient;
                List<string> everyModel, everyLora, everyClip;
                for (var attempt = 0; ; attempt++)
                {
                    everyModel = (await http.GetUnetFilenamesAsync(cts.Token)).Select(n => n.Replace('\\', '/')).ToList();
                    everyLora = (await http.GetLoraFilenamesAsync(cts.Token)).Select(n => n.Replace('\\', '/')).ToList();
                    everyClip = await http.GetModelFilenamesAsync("CLIPLoader", "clip_name", cts.Token);
                    // The client swallows a cancelled request and answers empty: a newer read has taken over.
                    if (cts.IsCancellationRequested) return;
                    if (everyModel.Count > 0 || everyLora.Count > 0) break;
                    if (attempt >= retries)
                    {
                        AddLog("⚠ ComfyUI did not return its model or LoRA lists (unreachable or too busy) — only the saved model is offered. " +
                               "Press ⟳ Server lists to try again.");
                        return;
                    }
                    if (attempt == 0) AddLog("ComfyUI did not return the model lists yet — trying again…");
                    await Task.Delay(ListRetryDelays[attempt], cts.Token);
                }

                var models = everyModel
                    .Where(n => n.StartsWith("h3-minimax/", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                ServerLoras = everyLora;
                _serverModels = everyModel;
                var loras = everyLora
                    .Where(n => n.StartsWith("H3/", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                // The H3 encoders (qwen3vl_*_minimax_h3*) first; anything else the server has after them.
                var clips = everyClip
                    .OrderBy(n => n.Contains("minimax_h3", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                OnUi(() =>
                {
                    var model = DiffusionModel;
                    var lora = Lora;
                    var encoder = TextEncoder;
                    foreach (var n in models) OfferModel(n);
                    foreach (var n in loras) OfferLora(n);
                    foreach (var n in clips) OfferTextEncoder(n);
                    DiffusionModel = model;
                    Lora = lora;
                    TextEncoder = encoder;
                });
                if (clips.Count > 0 && !clips.Contains(TextEncoder, StringComparer.OrdinalIgnoreCase))
                    AddLog($"⚠ Text encoder {Path.GetFileName(TextEncoder)} is not in the server's text_encoders.");
                if (models.Count > 0 && !models.Contains(DiffusionModel.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase))
                    AddLog($"⚠ {Path.GetFileName(DiffusionModel)} is not in the server's diffusion_models/h3-minimax.");
                if (loras.Count > 0 && Lora.Length > 0 && !loras.Contains(Lora.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase))
                    AddLog($"⚠ {Path.GetFileName(Lora)} is not in the server's loras/H3.");
                if (userAsked)
                    AddLog($"Server lists: {models.Count} model(s) in diffusion_models/h3-minimax, {loras.Count} LoRA(s) in loras/H3, {clips.Count} text encoder(s).");
                OnUi(() => { WarnMissingExtraLoras(); WarnMissingPikaFiles(); OnModelListsLoaded(); });
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // A newer read (⟳ Server lists) or Dispose took over.
            }
            catch (Exception ex)
            {
                AddLog($"Model lists could not be read ({ex.Message}).");
            }
        }

        // ── Settings ─────────────────────────────────────────────────────────────────────────────

        private static readonly HashSet<string> Persisted = new()
        {
            nameof(InitialImagePath), nameof(BeatsText), nameof(StyleText), nameof(BeatSeconds), nameof(SelectedAspectRatio),
            nameof(FirstPassMegapixels), nameof(FinalMegapixels), nameof(PreviewOnly), nameof(DiffusionModel), nameof(TextEncoder), nameof(Lora),
            nameof(LoraStrength), nameof(FirstPassSteps), nameof(LockFirstFrame), nameof(KeepInitialReference), nameof(JoinWhenDone),
            nameof(MaxFidelityReferences), nameof(RepairHandoffFace), nameof(FaceRepairStrength),
            nameof(FaceRefine), nameof(FaceRefineStrength),
            nameof(SettingText), nameof(WardrobeText), nameof(WardrobeImagePath),
            nameof(SelectedYakEngine), nameof(SelectedYakVoice),
            nameof(EngineStoryText), nameof(EngineDirection), nameof(EngineBeatCount), nameof(EngineWriter), nameof(EngineWithDialogue), nameof(EngineDynamicBeatTime),
            nameof(CharacterSheets), nameof(SheetEngine),
            nameof(BeatWorkflow), nameof(PikaMegapixels), nameof(LongFormMegapixels), nameof(LongFormSteps),
            nameof(PikaModel), nameof(PikaLora), nameof(PikaLoraStrength), nameof(RediverseLora), nameof(RediverseStrength),
        };

        protected override void OnPropertyChanged(PropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (_loading || e.PropertyName == null) return;
            if (IsPersistedProperty(e.PropertyName)) { Save(); ScheduleStorySave(); }
            else if (e.PropertyName == nameof(BaseSeed)) ScheduleStorySave();
        }

        private void Save()
        {
            var settings = _settingsService.Settings;
            if (settings == null) return;
            var s = Profile.Settings(settings);
            s.InitialImagePath = InitialImagePath;
            s.BeatsText = BeatsText;
            s.StyleText = StyleText;
            s.SettingText = SettingText;
            s.WardrobeText = WardrobeText;
            s.WardrobeImagePath = WardrobeImagePath;
            s.BeatSeconds = BeatSeconds;
            s.AspectRatio = SelectedAspectRatio;
            s.FirstPassMegapixels = FirstPassMegapixels;
            s.FinalMegapixels = FinalMegapixels;
            s.PreviewOnly = PreviewOnly;
            s.DiffusionModel = DiffusionModel;
            s.TextEncoder = TextEncoder;
            s.Lora = Lora;
            s.LoraStrength = LoraStrength;
            s.ExtraLoras = ExtraLoraRows();
            s.Recipes = Recipes.ToList();
            s.FirstPassSteps = FirstPassSteps;
            s.LockFirstFrame = LockFirstFrame;
            s.KeepInitialReference = KeepInitialReference;
            s.MaxFidelityReferences = MaxFidelityReferences;
            s.RepairHandoffFace = RepairHandoffFace;
            s.FaceRepairStrength = FaceRepairStrength;
            s.FaceRefine = FaceRefine;
            s.FaceRefineStrength = FaceRefineStrength;
            s.JoinWhenDone = JoinWhenDone;
            s.YakEngine = SelectedYakEngine;
            s.YakVoice = SelectedYakVoice;
            SaveStoryEngine(s);
            SaveCharacterSheets(s);
            SaveBeatWorkflow(s);
            SaveTabSettings(s);
            try { _settingsService.SaveSettings(settings); }
            catch (Exception ex) { _logger.LogWarning($"{Profile.Name}: could not save settings: {ex.Message}"); }
        }

        // ── Player ───────────────────────────────────────────────────────────────────────────────

        /// <summary>The video the player shows.</summary>
        [ObservableProperty] private string _activePreview = string.Empty;

        /// <summary>A still shown over the player (a beat's last frame); empty to show the video.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasPreviewImage), nameof(PreviewImage))]
        private string _previewImagePath = string.Empty;

        public bool HasPreviewImage => !string.IsNullOrEmpty(PreviewImagePath) && File.Exists(PreviewImagePath);
        public System.Windows.Media.Imaging.BitmapImage? PreviewImage => HasPreviewImage ? AsyncThumbnail.Decode(PreviewImagePath, 1280) : null;

        /// <summary>A card's picture clicked: the rendering beat brings its live preview back to the front;
        /// a finished beat shows its last frame.</summary>
        private void ShowBeat(FflfBeat? beat)
        {
            if (beat == null) return;
            if (beat.IsRendering)
            {
                PreviewImagePath = string.Empty;
                WatchingLive = true;
            }
            else if (beat.HasLastFrame)
            {
                WatchingLive = false;
                PreviewImagePath = beat.LastFramePath;
            }
        }

        private void Show(string video)
        {
            if (string.IsNullOrEmpty(video)) return;
            PreviewImagePath = string.Empty;
            ActivePreview = video;
        }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasJoined))]
        private string _joinedVideoPath = string.Empty;

        public bool HasJoined => !string.IsNullOrEmpty(JoinedVideoPath) && File.Exists(JoinedVideoPath);

        partial void OnJoinedVideoPathChanged(string value) => RefreshCommands();

        private void OpenFolder()
        {
            var path = HasJoined ? JoinedVideoPath : Beats.LastOrDefault(b => b.HasVideo)?.VideoPath;
            var folder = path == null ? null : Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) FolderOpener.Open(folder);
        }

        // ── Live sampler preview (the graph's ModelPreviewOverrideKJ) ───────────────────────────

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasLivePreview), nameof(ShowLivePreview))]
        private string _livePreviewPath = string.Empty;

        public bool HasLivePreview => !string.IsNullOrEmpty(LivePreviewPath);

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowLivePreview), nameof(ShowLiveCaption))]
        private string _livePreviewCaption = string.Empty;

        /// <summary>False while a finished beat (or the joined film) is being looked at during a run, so the live
        /// preview does not cover it; clicking the rendering beat's card, or a new run, brings it back.</summary>
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowLivePreview), nameof(ShowLiveCaption))]
        private bool _watchingLive = true;

        public bool ShowLivePreview => WatchingLive && HasLivePreview;
        public bool ShowLiveCaption => WatchingLive && LivePreviewCaption.Length > 0;

        private void SetLiveBeat(string? label) => OnUi(() =>
        {
            _livePreview.Reset();
            _liveBeatLabel = label ?? string.Empty;
            LivePreviewPath = string.Empty;
            LivePreviewCaption = label == null ? string.Empty : $"{label} · encoding the prompt…";
        });

        private void OnLivePreviewReceived(object? sender, string raw)
        {
            if (!IsProcessing || _liveBeatLabel.Length == 0) return;
            if (_livePreview.Write(raw) is not { } frame) return;
            var pass = frame.Pass > 1 ? " · refining" : string.Empty;
            var caption = frame.Step == 0
                ? $"{_liveBeatLabel}{pass} · starting noise"
                : $"{_liveBeatLabel}{pass} · step {frame.Step}/{frame.Total}";
            OnUi(() =>
            {
                if (_liveBeatLabel.Length == 0) return;
                LivePreviewPath = frame.Path;
                LivePreviewCaption = caption;
            });
        }

        // ── Running ──────────────────────────────────────────────────────────────────────────────

        public string GenerateLabel
        {
            get
            {
                var next = FirstUnfinished();
                if (Beats.Count == 0 || next < 0) return "▶ Generate";
                return next == 0 ? $"▶ Generate {Beats.Count} beat{(Beats.Count == 1 ? "" : "s")}" : $"▶ Continue from beat {next + 1}";
            }
        }

        public string ReadyHint
        {
            get
            {
                if (IsProcessing) return ProcessingStatus;
                if (!HasInitialImage) return "Pick the image the story opens on.";
                if (Beats.Count == 0) return "Paste the story beats.";
                if (FirstUnfinished() < 0) return HasJoined ? "Every beat is rendered and joined." : "Every beat is rendered.";
                if (UseLongForm)
                    return "Long Form: the story renders as one chain on the server — beats land in the strip as they finish, then the film.";
                return PreviewOnly ? "Draft mode: first pass only — quick, to check the action." : "Each beat: first pass, refine, RTX, encode.";
            }
        }

        private int FirstUnfinished()
        {
            for (var i = 0; i < Beats.Count; i++)
                if (Beats[i].State != FflfBeatState.Done || !Beats[i].HasVideo) return i;
            return -1;
        }

        /// <summary>A beat can render once the one before it has a last frame (or it is the first).</summary>
        private bool CanStartAt(int index) =>
            index == 0 ? HasInitialImage
            : index > 0 && index < Beats.Count && Beats[index - 1].IsDone && (UseLongForm ? Beats[index - 1].HasVideo : Beats[index - 1].HasLastFrame);

        private bool CanGenerate() => !IsProcessing && !IsEngineWriting && HasInitialImage && Beats.Count > 0 && FirstUnfinished() is var i && i >= 0 && CanStartAt(i);

        private void Stop()
        {
            _runCts?.Cancel();
            // Only this tab's own render is interrupted — while it still waits for the queue, another tab's job runs.
            if (!_holdingLease) return;
            AddLog("Stopping — interrupting the current beat…");
            _ = _comfyUIService.HttpClient.InterruptAsync();
        }

        /// <summary>Idle: any beat that can start. While the story renders: a finished beat — it is queued.</summary>
        private bool CanRedo(FflfBeat? beat)
        {
            if (beat == null) return false;
            var index = Beats.IndexOf(beat);
            // A Long Form chain is one prompt on the server: a beat is redone once it stops (⏹, then ↻).
            if (UseLongForm && IsProcessing) return false;
            return CanStartAt(index) && (!IsProcessing || beat.IsDone);
        }

        private async Task RedoAsync(FflfBeat beat)
        {
            var index = Beats.IndexOf(beat);
            if (index < 0 || !CanStartAt(index)) return;
            if (IsProcessing) { QueueRedo(beat, index); return; }
            ResetFrom(index);
            beat.Seed = NewSeed();
            AddLog($"↻ {beat.Label}: a new take (seed {beat.Seed}), and every beat after it again.");
            await RunAsync(index);
        }

        /// <summary>A Redo during a run. Every beat after the redone one starts on its last frame, so the beat
        /// rendering now (always a later one) is stopped and the run goes back to the redone beat, then on through
        /// the rest of the story.</summary>
        private void QueueRedo(FflfBeat beat, int index)
        {
            var current = _currentBeat;
            ResetFrom(index);
            beat.Seed = NewSeed();
            beat.Status = "↻ queued — renders next";
            if (current >= 0 && index > current)
            {
                AddLog($"↻ {beat.Label}: a new take (seed {beat.Seed}) — the run reaches it after beat {current + 1}.");
                return;
            }

            _redoFrom = _redoFrom < 0 ? index : Math.Min(_redoFrom, index);
            if (current < 0)
            {
                AddLog($"↻ {beat.Label}: a new take (seed {beat.Seed}) — renders next.");
                return;
            }

            AddLog($"↻ {beat.Label}: a new take (seed {beat.Seed}). Beat {current + 1} started on the old take's last frame, " +
                   $"so it stops now and renders again after {beat.Label}.");
            _beatCts?.Cancel();
            if (_holdingLease) _ = _comfyUIService.HttpClient.InterruptAsync();
        }

        private async Task RunAsync(int start)
        {
            if (IsProcessing || start < 0 || start >= Beats.Count || !CanStartAt(start)) return;

            IsProcessing = true;
            WatchingLive = true;
            PreviewImagePath = string.Empty;
            ProcessingProgress = 0;
            _runCts = new CancellationTokenSource();
            var ct = _runCts.Token;
            var started = DateTime.Now;
            var beats = Beats.ToList();
            try
            {
                ProcessingStatus = "Waiting for the ComfyUI queue…";
                RefreshCommands();
                using var lease = await _workflowCoordinator.AcquireAsync($"h3_{Profile.Key}", ct);
                _holdingLease = true;

                var template = string.Empty;
                if (BeatWorkflowFile is { } workflowFile)
                {
                    var workflowPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, workflowFile);
                    if (!File.Exists(workflowPath)) throw new FileNotFoundException($"Workflow file not found: {workflowFile}");
                    template = await File.ReadAllTextAsync(workflowPath, ct);
                }

                if (start == 0 || _runFolder.Length == 0) _runFolder = $"{Profile.Key}_{DateTime.Now:yyyyMMdd_HHmmss}";
                var initial = await UploadInitialAsync(ct);
                await PrepareCharacterSheetsAsync(ct);
                await PrepareRunAsync(ct);
                var aspect = ResolvedAspectRatio;
                AddLog($"Story: beats {start + 1}–{beats.Count} of {beats.Count}, " +
                       (beats.Any(b => b.Seconds > 0)
                           ? $"{string.Join(" / ", beats.Skip(start).Select(b => $"{SecondsFor(b):0.#}"))} s"
                           : $"{BeatSeconds:0.#} s each") +
                       $", {CanvasSummary}. {DescribeModel()}.");

                if (UseLongForm)
                {
                    await RenderLongFormAsync(start, beats, initial, aspect, ct);
                    ProcessingProgress = 100;
                    ProcessingStatus = HasJoined ? "Done — the story is rendered as one chain." : "Done — every beat rendered.";
                    return;
                }

                var i = start;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_redoFrom >= 0)
                    {
                        i = Math.Min(i, _redoFrom);
                        start = Math.Min(start, i);
                        _redoFrom = -1;
                    }
                    if (i >= beats.Count) break;

                    var beat = beats[i];
                    var beatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _beatCts = beatCts;
                    _currentBeat = i;
                    try
                    {
                        var startImage = i == 0 ? initial : await StartFrameAfterAsync(beats[i - 1], initial, beatCts.Token);
                        // H3 takes four pictures: with three sheets the opening image steps aside (the sheets carry the cast).
                        var identity = i > 0 && KeepInitialReference && _runSheets.Count < FflfCast.MaxSheets ? initial : null;
                        await RenderBeatAsync(template, beat, i, beats.Count, start, startImage, identity, aspect, beatCts.Token);
                        // ✨ Before the next beat starts on its last frame, so the refined face is carried on.
                        if (FaceRefine && !PreviewOnly)
                            await RefineBeatFaceAsync(beat, i, template, beatCts.Token);
                        i++;
                    }
                    catch (Exception) when (beatCts.IsCancellationRequested && !ct.IsCancellationRequested)
                    {
                        // A Redo of an earlier beat stopped this one: it renders again from that beat's new last frame.
                        beat.Reset();
                        beat.Seed = 0;
                    }
                    finally
                    {
                        _currentBeat = -1;
                        _beatCts = null;
                        beatCts.Dispose();
                    }
                }

                ProcessingProgress = 100;
                if (JoinWhenDone && beats.Count >= 2 && beats.All(b => b.HasVideo))
                    await JoinAsync(ct);
                ProcessingStatus = HasJoined ? "Done — every beat rendered and joined." : "Done — every beat rendered.";
            }
            catch (OperationCanceledException)
            {
                ProcessingStatus = "Stopped.";
                AddLog("Stopped. Generate carries on from the first beat without a take.");
            }
            catch (Exception ex)
            {
                ProcessingStatus = $"Failed: {ex.Message}";
                AddLog($"Failed: {ex.Message}");
                _logger.LogError(ex, $"{Profile.Name} run failed");
            }
            finally
            {
                foreach (var b in beats.Where(b => b.State == FflfBeatState.Rendering))
                {
                    b.State = FflfBeatState.Pending;
                    b.Status = string.Empty;
                }
                _holdingLease = false;
                _redoFrom = -1;
                SetLiveBeat(null);
                IsProcessing = false;
                _runCts?.Dispose();
                _runCts = null;
                if (_reparsePending) { _reparsePending = false; ReparseBeats(); }
                ScheduleStorySave();
                OnPropertyChanged(nameof(BeatSummary));
                RefreshCommands();
                AddLog($"Took {(DateTime.Now - started):h\\:mm\\:ss}.");
            }
        }

        private async Task<string> UploadInitialAsync(CancellationToken ct)
        {
            if (!HasInitialImage) throw new InvalidOperationException("Pick the image the story opens on.");
            if (_uploadedInitial != null && _uploadedInitialFor == InitialImagePath) return _uploadedInitial;
            ProcessingStatus = "Sending the opening image to ComfyUI…";
            var name = await _comfyUIService.UploadImageAsync(InitialImagePath, ct);
            if (string.IsNullOrEmpty(name)) throw new InvalidOperationException("The opening image could not be uploaded.");
            _uploadedInitial = name;
            _uploadedInitialFor = InitialImagePath;
            return name;
        }

        /// <summary>The previous beat's last frame on the server — uploaded again if this session has not sent it.</summary>
        private async Task<string> LastFrameOfAsync(FflfBeat previous, CancellationToken ct)
        {
            if (previous.UploadedLastFrame.Length > 0) return previous.UploadedLastFrame;
            if (!previous.HasLastFrame) throw new InvalidOperationException($"{previous.Label} has no last frame to start the next beat on.");
            previous.UploadedLastFrame = await _comfyUIService.UploadImageAsync(previous.LastFramePath, ct);
            return previous.UploadedLastFrame;
        }

        /// <summary>
        /// The frame the beat after <paramref name="previous"/> starts on: its last frame, with the opening image's
        /// face put back when <see cref="RepairHandoffFace"/> is on. Without the repair every beat inherits the face
        /// the one before ended on, and the small changes of each beat add up — by beat 10 it is someone else.
        /// A repair that fails falls back to the plain last frame rather than stopping the story.
        /// </summary>
        private async Task<string> StartFrameAfterAsync(FflfBeat previous, string initial, CancellationToken ct)
        {
            var raw = await LastFrameOfAsync(previous, ct);
            if (!RepairHandoffFace) return raw;

            var key = $"{initial}|{FaceRepairStrength:0.00}";
            if (previous.RepairedFor == key && previous.UploadedRepairedFrame.Length > 0) return previous.UploadedRepairedFrame;
            if (previous.RepairedFor == key && File.Exists(previous.RepairedFramePath))
            {
                previous.UploadedRepairedFrame = await _comfyUIService.UploadImageAsync(previous.RepairedFramePath, ct);
                return previous.UploadedRepairedFrame;
            }

            var index = Beats.IndexOf(previous);
            var label = $"Beat {index + 2}";
            var started = DateTime.Now;
            try
            {
                ProcessingStatus = $"{label}: restoring the face on {previous.Label}'s last frame…";
                OnPropertyChanged(nameof(ReadyHint));
                var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, FflfGraph.FaceRepairWorkflowFileName);
                if (!File.Exists(path)) throw new FileNotFoundException($"Workflow file not found: {FflfGraph.FaceRepairWorkflowFileName}");
                var template = await File.ReadAllTextAsync(path, ct);
                var prefix = $"video/{Profile.Key}/{_runFolder}/beat_{index + 1:D2}_last_face";
                var graph = FflfGraph.BuildFaceRepair(template, raw, initial, previous.Seed > 0 ? previous.Seed : NewSeed(), FaceRepairStrength, prefix);

                var promptId = await _comfyUIService.ExecuteWorkflowAsync(graph, null, ct, TimeSpan.FromMinutes(10));
                if (string.IsNullOrEmpty(promptId)) throw new InvalidOperationException("ComfyUI returned no prompt id.");
                var byNode = await _comfyUIService.HttpClient.GetOutputsByNodeAsync(promptId, ct);
                var file = byNode.TryGetValue(FflfGraph.FaceRepairSaveNode, out var outs) ? outs.FirstOrDefault() : null;
                var local = file == null ? null : await FetchOutputFileAsync(file, ct);
                if (local == null) throw new InvalidOperationException("the repaired frame was not saved.");

                previous.RepairedFramePath = Keep(local, $"{_runFolder}_beat{index + 1:D2}_last_face");
                previous.UploadedRepairedFrame = await _comfyUIService.UploadImageAsync(previous.RepairedFramePath, ct);
                previous.RepairedFor = key;
                AddLog($"{label} starts on {previous.Label}'s last frame with the opening face restored " +
                       $"(strength {FaceRepairStrength:0.00}, {(DateTime.Now - started):m\\:ss}).");
                return previous.UploadedRepairedFrame;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                AddLog($"⚠ {label}: the face repair failed ({ex.Message}) — starting on the plain last frame.");
                _logger.LogWarning($"{Profile.Name} face repair failed: {ex}");
                return raw;
            }
        }

        private async Task RenderBeatAsync(string template, FflfBeat beat, int index, int total, int start,
                                           string startImage, string? identityImage, string aspect, CancellationToken ct)
        {
            if (beat.Seed <= 0) beat.Seed = index == 0 ? BaseSeed : NewSeed();
            var label = $"Beat {index + 1}/{total}";
            beat.State = FflfBeatState.Rendering;
            beat.Status = "rendering…";
            ProcessingStatus = $"{label}: {Shorten(beat.Text, 70)}";
            OnPropertyChanged(nameof(ReadyHint));

            string? dialogue;
            try { dialogue = await UploadDialogueAsync(beat, ct); }
            catch { beat.State = FflfBeatState.Failed; beat.Status = "dialogue upload failed"; throw; }
            var prompt = ComposeBeatPrompt(beat, index, total, identityImage != null);
            if (dialogue != null) prompt = FflfGraph.WithDialogueDirection(prompt);
            var request = CustomizeRender(new FflfBeatRender
            {
                StartImage = startImage,
                IdentityImage = identityImage,
                CastImages = _runSheets.Select(r => r.Uploaded).ToList(),
                Prompt = prompt,
                Seconds = SecondsFor(beat),
                DialogueAudio = dialogue,
                Seed = beat.Seed,
                AspectRatio = aspect,
                FirstPassMegapixels = FirstPassMegapixels,
                FinalMegapixels = FinalMegapixels,
                FirstPassSteps = FirstPassSteps,
                PreviewOnly = PreviewOnly,
                DiffusionModel = DiffusionModel,
                TextEncoder = TextEncoder,
                Lora = Lora,
                LoraStrength = LoraStrength,
                ExtraLoras = ActiveExtraLoras(),
                LockFirstFrame = LockFirstFrame,
                MaxFidelityReferences = MaxFidelityReferences,
                OutputPrefix = $"video/{Profile.Key}/{_runFolder}/beat_{index + 1:D2}{(PreviewOnly ? "_draft" : string.Empty)}",
            }, index);
            var graph = BuildBeatGraph(template, request, index, out var pruned);
            AddLog($"{label} — seed {beat.Seed}, starts on {(index == 0 ? "the opening image" : $"beat {index}'s last frame")}" +
                   (UsePikaFlex ? " (PikaFlex first_frame)" : $"{(LockFirstFrame ? " (anchored at frame 0)" : " (reference only)")}, {pruned} node(s) pruned") +
                   (_runSheets.Count > 0 ? $", {_runSheets.Count} character sheet(s)" : string.Empty) +
                   (dialogue != null ? $", {request.Seconds:0.#} s, lips locked to {Path.GetFileName(beat.DialoguePath)}." : "."));

            var share = 1.0 / Math.Max(1, total - start);
            var done = index - start;
            var renderStart = DateTime.Now;
            var progress = new Progress<FlipPix.ComfyUI.Models.ProgressMessage>(msg =>
            {
                if (msg.Data == null || msg.Data.Max <= 0 || msg.Data.Max > 60) return;
                // Pass 1 runs the first-pass steps; the refine runs the second-pass schedule.
                var frac = (double)msg.Data.Value / msg.Data.Max;
                bool secondPass;
                double within;
                if (UsePikaFlex)
                {
                    // One ReDiverse step, then the rest of the LCM schedule.
                    secondPass = msg.Data.Max > PikaFlexGraph.RediverseSteps;
                    within = secondPass ? 0.15 + 0.8 * frac : 0.15 * frac;
                }
                else
                {
                    secondPass = !PreviewOnly && msg.Data.Max != FirstPassSteps;
                    within = PreviewOnly ? frac : secondPass ? 0.6 + 0.35 * frac : 0.6 * frac;
                }
                ProcessingProgress = (done + within) * share * 100;
                ProcessingStatus = $"{label}{(secondPass ? " · refining" : string.Empty)} — step {msg.Data.Value}/{msg.Data.Max} · {(DateTime.Now - renderStart):m\\:ss}";
                OnPropertyChanged(nameof(ReadyHint));
            });

            SetLiveBeat(label);
            string promptId;
            try
            {
                promptId = await _comfyUIService.ExecuteWorkflowAsync(graph, progress, ct, TimeSpan.FromHours(2));
            }
            catch
            {
                beat.State = FflfBeatState.Failed;
                beat.Status = "failed";
                throw;
            }
            finally { SetLiveBeat(null); }
            if (string.IsNullOrEmpty(promptId)) throw new InvalidOperationException("ComfyUI returned no prompt id — the graph may have errors.");

            ProcessingStatus = $"{label}: fetching the take…";
            var byNode = await _comfyUIService.HttpClient.GetOutputsByNodeAsync(promptId, ct);
            var videoFile = byNode.TryGetValue(VideoOutputNode, out var vids)
                ? vids.FirstOrDefault(f => f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) ?? vids.FirstOrDefault()
                : byNode.Values.SelectMany(f => f).LastOrDefault(f => f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase));
            var frameFile = byNode.TryGetValue(LastFrameOutputNode, out var frames) ? frames.FirstOrDefault() : null;

            var video = videoFile == null ? null : await FetchOutputFileAsync(videoFile, ct);
            if (video == null) { beat.State = FflfBeatState.Failed; throw new InvalidOperationException($"{label}: ComfyUI reported no video. Check the ComfyUI console."); }
            var frame = frameFile == null ? null : await FetchOutputFileAsync(frameFile, ct);
            if (frame == null) { beat.State = FflfBeatState.Failed; throw new InvalidOperationException($"{label}: the last frame was not saved, so the next beat has nothing to start on."); }

            beat.VideoPath = video;
            beat.OriginalVideoPath = string.Empty;   // a new take: nothing refined yet
            beat.OriginalLastFramePath = string.Empty;
            beat.LastFramePath = Keep(frame, $"{_runFolder}_beat{index + 1:D2}_last");
            beat.UploadedLastFrame = string.Empty;   // uploaded when the next beat needs it
            beat.RenderedText = beat.Text;
            beat.RenderedDialogue = beat.DialoguePath;
            beat.State = FflfBeatState.Done;
            beat.Status = $"seed {beat.Seed} · {(DateTime.Now - renderStart):m\\:ss}";
            ResultVideoPath = video;
            ResultVideoInfo = $"{beat.Label} · {Path.GetFileName(video)}";
            HasResult = true;
            Show(video);
            OnPropertyChanged(nameof(BeatSummary));
            RefreshCommands();   // its Redo can be queued while the next beat renders
            ScheduleStorySave();
            AddLog($"{label} done in {(DateTime.Now - renderStart):m\\:ss}: {video}");
        }

        // ── Join ─────────────────────────────────────────────────────────────────────────────────

        private async Task JoinNowAsync()
        {
            if (IsProcessing) return;
            IsProcessing = true;
            try { await JoinAsync(CancellationToken.None); }
            catch (Exception ex) { AddLog($"Join failed: {ex.Message}"); ProcessingStatus = "Join failed — see the log."; }
            finally { IsProcessing = false; RefreshCommands(); }
        }

        /// <summary>Joins every rendered beat, in order, up to the first gap.</summary>
        private async Task JoinAsync(CancellationToken ct)
        {
            var clips = Beats.TakeWhile(b => b.HasVideo).Select(b => b.VideoPath).ToList();
            if (clips.Count < 2) { AddLog("Join: at least two rendered beats in a row are needed."); return; }
            var ffmpeg = FindFFmpeg() ?? throw new InvalidOperationException("FFmpeg not found — install it to join the beats.");

            ProcessingStatus = $"Joining {clips.Count} beats…";
            var folder = Path.GetDirectoryName(clips[0]) ?? WorkRoot;
            var output = Path.Combine(folder, $"{(_runFolder.Length > 0 ? _runFolder : Profile.Key)}_joined_{DateTime.Now:HHmmss}.mp4");
            var withAudio = clips.All(HasAudioStream);
            // Long Form beats do not repeat the frame before them: the carried prefix is trimmed on the server.
            var dropFirst = LockFirstFrame && !UseLongForm;
            var args = FflfGraph.JoinArguments(clips, output, dropFirstFrame: dropFirst, withAudio);
            await Task.Run(() => RunFFmpeg(ffmpeg, args), ct);
            if (!File.Exists(output)) throw new InvalidOperationException("FFmpeg did not write the joined video.");

            JoinedVideoPath = output;
            ResultVideoPath = output;
            ResultVideoInfo = $"Joined · {clips.Count} beats · {Path.GetFileName(output)}";
            HasResult = true;
            Show(output);
            ScheduleStorySave();
            try { await LocalCopyService.CopyVideoAsync(output); } catch { /* the joined file is on the share either way */ }
            AddLog($"Joined {clips.Count} beats{(dropFirst ? " (repeated join frames dropped)" : string.Empty)}: {output}");
        }

        // ── Helpers ──────────────────────────────────────────────────────────────────────────────

        protected static long NewSeed() => Random.Shared.NextInt64(1, 999_999_999_999_999L);

        private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

        /// <summary>Copies a server output into this tab's work folder, so it outlives the download cache.</summary>
        private string Keep(string path, string name)
        {
            Directory.CreateDirectory(WorkRoot);
            var target = Path.Combine(WorkRoot, $"{name}{Path.GetExtension(path)}");
            File.Copy(path, target, overwrite: true);
            return target;
        }

        protected static void OnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) action();
            else dispatcher.Invoke(action);
        }
    }
}
