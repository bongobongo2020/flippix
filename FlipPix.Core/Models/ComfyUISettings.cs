using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FlipPix.Core.Models;

public class ComfyUISettings
{
    public string BaseUrl { get; set; } = "http://localhost:8188";
    public int ConnectionTimeout { get; set; } = 10000; // 10 seconds
    public int UploadTimeoutMilliseconds { get; set; } = 600000; // 10 minutes for large file uploads
    public int MaxRetries { get; set; } = 3;
    public int RetryDelayMilliseconds { get; set; } = 2000;
    public string ComfyUIFolderPath { get; set; } = string.Empty;
    public string OutputFolderPath { get; set; } = string.Empty;
    public string RemoteOutputFolderPath { get; set; } = string.Empty; // Network path to remote ComfyUI output folder
    public string RemoteLoraFolderPath { get; set; } = string.Empty; // Network path to remote ComfyUI LoRA folder
    public string KreaLoraFolderPath { get; set; } = string.Empty; // Network path to the Krea2 LoRA folder (e.g. loras\krea2)
    // Trigger word to prepend to the prompt for each Krea2 LoRA, keyed by the LoRA file name
    // (lower-cased, no extension). Seeded from the file name the first time a LoRA is picked;
    // a correction typed into the Krea2 LoRA row is remembered here for every later session.
    public Dictionary<string, string> KreaLoraTriggerWords { get; set; } = new();

    public string WslModelsFolderPath { get; set; } = string.Empty; // Windows models folder to expose to a WSL ComfyUI (e.g. E:\aimodels\comfyui\models)

    // Network/UNC path to a REMOTE ComfyUI's "models" folder. Lets the missing-model resolver
    // install (download/copy) weights for a remote server FlipPix can't reach via local disk.
    // Empty until the user points at it the first time a remote model is missing.
    public string RemoteModelsFolderPath { get; set; } = string.Empty;

    // Folders the user has pointed at when locating an already-downloaded model (e.g. another
    // ComfyUI's models dir, or a downloads folder). The missing-model resolver scans these first,
    // silently, on every future miss so the "where is it?" prompt only happens once. Most-recent first.
    public List<string> UserModelSourceFolders { get; set; } = new();

    // VRAM tier: controls whether the app loads full-size workflows or the memory-optimized
    // ones under workflow/16gb. "auto" decides from the GPU VRAM reported by ComfyUI's
    // /system_stats; "full" / "16gb" force a tier regardless of detection.
    public string VramTier { get; set; } = "auto"; // auto | full | 16gb
    // Last GPU VRAM (GB) detected from /system_stats. 0 = unknown / not yet detected.
    public double DetectedVramGb { get; set; } = 0;

    public List<SavedCameraPrompt> SavedCameraPrompts { get; set; } = new();

    /// <summary>
    /// What the 🌀 MiniMax I2V tab puts in the draft-idea box when &lt;Picture 1&gt; turns out to be a
    /// stereoscopic pair packed into one frame. <c>{LAYOUT}</c> is replaced with "side-by-side" or
    /// "over-under" to match what was detected.
    ///
    /// <para>Editable because the wording is source-specific — "wide-angle fisheye" is right for VR180
    /// footage and wrong for a stereo photograph, and the tab has no way to tell which it is looking at.
    /// Blank turns the auto-insert off.</para>
    /// </summary>
    public string MiniMaxI2VStereoPrompt { get; set; } = MiniMaxI2VStereoPromptDefault;

    /// <summary>The autosaved draft or prompt-library take the MiniMax I2V idea box held when last touched,
    /// put back on launch. Empty when the box was left cleared.</summary>
    public string MiniMaxI2VActiveDraftId { get; set; } = string.Empty;

    /// <summary>The shipped wording for <see cref="MiniMaxI2VStereoPrompt"/>, and what Reset restores.</summary>
    public const string MiniMaxI2VStereoPromptDefault =
        "The video maintains the identity and appearance of <Subject 2> from <Picture 2>. "
        + "The visual style retains the wide-angle fisheye lens distortion and stereoscopic 3D "
        + "{LAYOUT} format of <Picture 1>, with <Subject 2> as the central figure.";
    // ── 🌀 MiniMax I2V: the render stack ────────────────────────────────────────────────────────
    // The tab drives one graph (h3-minimax-i2v.json), so a "stack" here is not a second file the way it is
    // on ⚡ H3 Express — it is that graph sampled the way the Express stack it is named for samples: its
    // checkpoint, its sampler and scheduler, its sigma shift, its own LoRAs and, on 🍥/🐰, its relay. See
    // MiniMaxI2VViewModel.Stacks.cs for exactly what each one writes.
    //
    // Stored as the enum's name rather than a bool per stack: the Express flags predate the radio group and
    // have to be reconciled at startup, which is a bug this tab does not need to inherit. An unknown or
    // missing value falls back to Shipped — the graph as authored.
    public string MiniMaxI2VStack { get; set; } = "Shipped";

    // ✴️'s sub-option, as on Express: the Singularity checkpoint and its 12/3 shift, sampled er_sde/beta at
    // 12 steps instead of euler/simple at 10.
    public bool MiniMaxI2VSingularityErSde { get; set; }

    // The checkpoint the tab loads, as ComfyUI names it under diffusion_models/. Empty = whatever the chosen
    // stack ships. Picking a stack moves this onto that stack's checkpoint; changing it afterwards sticks.
    public string MiniMaxI2VDiffusionModel { get; set; } = string.Empty;

    // Sampling steps per checkpoint, keyed by model name (lowercased, forward slashes) — the same scheme as
    // H3ExpressStepsByModel, and for the same reason: the count belongs to the weights, not to the tab. A
    // checkpoint that has never been set is absent and renders at its stack's authored count.
    public Dictionary<string, int> MiniMaxI2VStepsByModel { get; set; } = new();

    // Up to five LoRAs from loras/H3, stacked onto the checkpoint in list order. The graph ships five
    // switched LoraLoaderModelOnly seats, which is where these land; an empty list leaves all five off.
    public List<MiniMaxI2VLora> MiniMaxI2VLoras { get; set; } = new();

    // Fixed sigmas on the finishing pass of the latent upscale: 3, 4 or 5. Three is what the graph ships.
    public int MiniMaxI2VUpscaleSteps { get; set; } = 3;

    // RIFE on the finished frames, 24 → 48 fps. Off by default: unlike the Express graphs this one is not
    // authored with it, so it is an addition rather than a setting.
    public bool MiniMaxI2VUseRife { get; set; }

    // Which graph 🌀 MiniMax I2V submits: "Ref2VA" (h3-minimax-i2v.json, the references + continuations
    // graph every stack above patches), "Ultra" (h3-minimax-ultra.json, JunkunStudio's All-In-One Ultra
    // with SelfLift full-res tiled sampling) or "TwoPass" (h3-erosmax-2pass.json, the ErosMax b7 Turbo
    // two-pass graph with RefMods and video continuation). Unknown or missing falls back to Ref2VA.
    public string MiniMaxI2VWorkflow { get; set; } = "Ref2VA";

    // The All-In-One Ultra card. Its defaults are the authored workflow's own values, which is what was
    // tested on the server — see MiniMaxI2VUltraOptions.
    public MiniMaxI2VUltraOptions MiniMaxI2VUltra { get; set; } = new();

    // The 🌹 ErosMax 2-Pass card, defaulting to the authored workflow's values — see MiniMaxI2VTwoPassOptions.
    public MiniMaxI2VTwoPassOptions MiniMaxI2VTwoPass { get; set; } = new();

    public LMStudioSettings LMStudioSettings { get; set; } = new LMStudioSettings();

    // H3 Video Editor settings
    public H3VideoEditorSettings H3VideoEditor { get; set; } = new H3VideoEditorSettings();

    /// <summary>
    /// Where ComfyUI's outputs land <i>as seen from this machine</i>, for a local or remote server.
    ///
    /// <para>There are two configured paths and only one of them is right for a given server, so every
    /// caller used to write <c>isRemote ? RemoteOutputFolderPath : OutputFolderPath</c> by hand. That
    /// picks a path even when it is stale or unreachable — a remote setup whose
    /// <see cref="RemoteOutputFolderPath"/> points at a dead network drive would keep scanning it and
    /// ignore the perfectly good <see cref="OutputFolderPath"/> the user had just corrected, because
    /// the main Settings window only ever edited the latter.</para>
    ///
    /// <para>So: prefer the path that matches the server, but fall back to the other one when the
    /// preferred path is unset or not reachable. When neither is reachable the preferred path is
    /// returned unchanged, so logs and error messages name the folder the user actually configured.</para>
    /// </summary>
    public string ResolveOutputFolder(bool isRemote)
    {
        var preferred = (isRemote ? RemoteOutputFolderPath : OutputFolderPath) ?? string.Empty;
        var fallback = (isRemote ? OutputFolderPath : RemoteOutputFolderPath) ?? string.Empty;

        if (IsReachableFolder(preferred)) return preferred;
        if (IsReachableFolder(fallback)) return fallback;

        return string.IsNullOrWhiteSpace(preferred) ? fallback : preferred;
    }

    // Probing a disconnected network drive can block for seconds, and the callers below sit in
    // polling loops, so remember the answer briefly. A folder that appears (or disappears) is
    // picked up on the next expiry rather than instantly, which is fine for an output directory.
    private static readonly ConcurrentDictionary<string, (DateTime Probed, bool Exists)> _folderProbes =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan FolderProbeTtl = TimeSpan.FromSeconds(30);

    /// <summary>True when <paramref name="path"/> is set and currently resolves to a real directory.</summary>
    public static bool IsReachableFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        var now = DateTime.UtcNow;
        if (_folderProbes.TryGetValue(path, out var cached) && now - cached.Probed < FolderProbeTtl)
            return cached.Exists;

        bool exists;
        try { exists = Directory.Exists(path); }
        catch { exists = false; }   // unreachable share, denied, malformed path

        _folderProbes[path] = (now, exists);
        return exists;
    }

    /// <summary>
    /// Last-used browse folder per dialog context, keyed by an arbitrary caller key
    /// (e.g. "wanscail.image", "wanscail.video"). Lets each browse button reopen where it
    /// was last used, persisted across app restarts. The reserved key "__global__" holds the
    /// most-recent folder across all callers and is used as a fallback for keyless dialogs.
    /// </summary>
    public Dictionary<string, string> LastBrowseFolders { get; set; } = new();

    // ComfyUI crash detection and restart settings
    public bool AutoRestartComfyUI { get; set; } = true;
    public string ComfyUIRestartScriptPath { get; set; } = string.Empty;
    public int ComfyUIRestartDelaySeconds { get; set; } = 10; // Wait time before attempting restart
    public int ComfyUIStartupTimeoutSeconds { get; set; } = 300; // Max wait time for ComfyUI to start (5 minutes for large model loading)

    // Story Generator Q last used folder locations
    public string StoryGeneratorPromptJsonFolder { get; set; } = string.Empty;
    public string StoryGeneratorInputImageFolder { get; set; } = string.Empty;

    // Story Generator Q — Z mode LoRA settings (persisted across sessions)
    public bool StoryImageQZLoraEnabled { get; set; } = false;
    public string StoryImageQZSelectedLora { get; set; } = string.Empty;
    public double StoryImageQZLoraStrengthModel { get; set; } = 1.0;

    // Story Image Generator (Z) last used folder locations
    public string StoryImageGeneratorPromptJsonFolder { get; set; } = string.Empty;

    // Enhance Video last used folder location
    public string EnhanceVideoFolder { get; set; } = string.Empty;

    // Video Generator last used folder locations
    public string VideoGeneratorImageFolder { get; set; } = string.Empty;
    public string VideoGeneratorStoryPromptJsonFolder { get; set; } = string.Empty;
    public string VideoGeneratorStoryImagesFolder { get; set; } = string.Empty;

    // Story Video Generator last used folder locations
    public string StoryVideoPromptsFolder { get; set; } = string.Empty;

    // Video Generator workflow settings
    public string SelectedVideoWorkflow { get; set; } = "ltx2_i2v"; // Default to LTXV
    public int Ltx23FrameCount { get; set; } = 240;

    // Scail 2 tab: internal per-chunk window (frames) for the SCAIL2 hi-res loop (workflow node 45
    // "VIDEO BATCH SIZE"). Lower = less peak VRAM per pass (avoids OOM on long clips). Default 40 is
    // safe on a 24GB card; persisted so the choice survives restarts.
    public int Scail2VideoBatchSize { get; set; } = 40;

    // Scail 2 tab: output resolution for the final SCAIL II video. "auto" (the default) sizes the
    // generation canvas from the driving video's own aspect ratio at ≈960×544 worth of pixels, so the
    // character image is never stretched onto a canvas of a different shape. A concrete "WxH" (e.g.
    // "1280x720") forces that exact canvas instead, and "0x0" keeps the workflow's authored 640×960 one.
    // Persisted so the choice survives restarts.
    public string Scail2Resolution { get; set; } = "auto";

    // Scail 2 tab: keep the driving video's original background (SCAIL2 "replacement" mode, node 39) and
    // regenerate only the swapped character, instead of regenerating the whole frame ("animation" mode).
    // Keeping the original background composites the real scene every frame, so a static background (e.g.
    // a waterfall) cannot colour-drift or soften across the autoregressive chunks. Persisted per user.
    public bool Scail2KeepOriginalBackground { get; set; } = false;

    // Scail 2 tab: run the segmentation-control workflow's post pass — RIFE frame interpolation (2×) then
    // the RTX Video Super Resolution upscale (2×) — instead of saving the raw sampler output. Doubles both
    // the frame rate and the resolution at the cost of a longer run, and needs the RIFE + nvidia-vfx nodes
    // installed. Off by default so the tab works on a plain SCAIL install. Persisted per user.
    public bool Scail2Interpolate { get; set; } = false;

    // H3 Eros tab: which diffusion_models/h3-minimax checkpoint the seed hunt and the finish are sampled
    // with, as ComfyUI names it (e.g. "h3-minimax/minimax_h3_ref2va_pruned_int8_convrot.safetensors").
    // Empty means "whatever the workflow file ships", which is what an install that has never touched the
    // dropdown gets. Persisted per user so a comparison run survives a restart.
    public string H3ErosDiffusionModel { get; set; } = string.Empty;

    // H3 4-Step tab: the same dropdown, its own slot. Kept separate from H3ErosDiffusionModel because the
    // two tabs render different graphs — Eros's twelve-step hybrid and the 4-step turbo checkpoint are not
    // interchangeable, and sharing one field would have each tab silently reset the other's choice.
    public string H34StepDiffusionModel { get; set; } = string.Empty;

    // H3 VR tab: the same dropdown again, its own slot. The VR180 SBS LoRA sits on top of whichever
    // checkpoint is chosen here, so the choice that reads best in a headset is not necessarily the one
    // either of the other two tabs settled on.
    public string H3VrDiffusionModel { get; set; } = string.Empty;

    // Where already-built character sheets are kept, so loading a cast photo the app has seen before brings
    // its sheet back instead of paying Qwen-Image-Edit for it again. Empty means the default,
    // Pictures/cast/sheets; ⚡ H3 Express keeps the cast photos it generates one level up, in Pictures/cast.
    public string CastSheetLibraryFolder { get; set; } = string.Empty;

    // H3 Batch tab: the folder of story .txt files it walks, and its own diffusion-model slot. The folder
    // is remembered because a batch folder is a place you come back to, often with two more files in it.
    public string H3BatchFolder { get; set; } = string.Empty;
    public string H3BatchDiffusionModel { get; set; } = string.Empty;

    // H3 Batch tab: whether the batch renders every story through the H3 VR workflow (the VR180 SBS LoRA
    // on top of the same Eros hunt) rather than as ordinary flat films. Persisted because a folder of
    // stories is usually all one kind of film — once it is a VR folder it stays one.
    public bool H3BatchRenderAsVr { get; set; }

    // H3 Batch tab: whether the batch renders every story through the Singularity stack
    // (h3-singularity.json — the Singularity ref2va checkpoint, the comfy-kitchen attention backend,
    // chunked feed-forward, fp16 accumulation, euler/simple at 10 steps) instead of the Eros one.
    // Persisted for the same reason the VR flag is: a folder of stories is rendered as one set, and
    // half of it on a different checkpoint is a folder of films that do not match each other.
    public bool H3BatchUseSingularity { get; set; }
    // ✴️'s sub-option: the Singularity graph, its sigma shift kept, sampled er_sde/beta at 12 steps (the Eros
    // sampler) instead of euler/simple at 10. Off by default — euler/simple is what the author measured.
    public bool H3BatchSingularityErSde { get; set; }

    // H3 Express tab: H3 Batch without the seed hunt. Its own folder and model slot, so the two tabs can be
    // pointed at different folders, and its own Singularity flag — which defaults ON here, because the
    // quickest stack is the one a tab named for speed should start on.
    public string H3ExpressFolder { get; set; } = string.Empty;
    public string H3ExpressDiffusionModel { get; set; } = string.Empty;
    public bool H3ExpressUseSingularity { get; set; } = true;
    public bool H3ExpressSingularityErSde { get; set; }
    // 🍥 The third stack: the author's TaoMate relay (h3-taomate.json) — one ten-step schedule handed from
    // the base weights to the TaoMate 3-step LoRA halfway through, finished with an RTX frame-space upscale
    // instead of a latent one. Mutually exclusive with Singularity above; the Express tab's radio group
    // keeps the two in step, and this wins if both are somehow set.
    public bool H3ExpressUseTaoMate { get; set; }
    // 🐰 The fourth stack: the author's BUNNY 12GB Universal render (h3-bunny.json) — one schedule extended
    // through the mid sigmas and split at 75%, the action structure sampled on the Combat LoRA at full
    // strength and the last quarter run out as a cleanup that does not re-noise, then the tab's own latent
    // upscale. Mutually exclusive with the two above; the Express tab's radio group keeps them in step.
    public bool H3ExpressUseBunny { get; set; }
    // 🦠 The fifth stack: PlagueKind's sparse-attention render (h3-parasyte.json) — the Parasyte turbo LoRA
    // on the fl2va/ref2va hybrid at res_multistep/simple, H3SLAAttention last on the model wire, and a
    // finish that does the upscale and the second pass in one MMH3UltimateUpscale node. Mutually exclusive
    // with the three above; the Express tab's radio group keeps them in step.
    public bool H3ExpressUseParasyte { get; set; }
    // 🌊 The sixth stack: Video Rebirth's HyperFlow 8-step adapter (h3-hyperflow.json) on the ref2va pruned
    // checkpoint — euler on the adapter's own sigma grid, the Sol-Attn recipe ahead of it, the curve refit
    // on, then the tab's own latent upscale. Mutually exclusive with the four above.
    public bool H3ExpressUseHyperFlow { get; set; }
    // MiniMax I2V: render a location plate (an empty set, Qwen Image 2512) into a free reference slot on
    // Analyze, so the take is staged in a real place rather than a flat one.
    public bool MiniMaxI2VAutoLocationPlate { get; set; } = true;
    // Sampling steps per checkpoint: the first-pass step count the Express tab renders with, keyed by the
    // model name it was set for (lowercased, forward slashes). A checkpoint that has never been set is not
    // in here at all and renders at the step count its stack was authored at — Singularity's 10, the Eros
    // hybrid's 12, the TaoMate relay's 10 — so this only ever holds the counts that were chosen on purpose.
    public Dictionary<string, int> H3ExpressStepsByModel { get; set; } = new();

    // Optional LoRAs from loras/H3, chained onto whichever checkpoint the tab samples, in list order. A row
    // at strength 0, or with no name, is left out of the submitted graph rather than loaded as a no-op.
    public List<H3ExpressLoraChoice> H3ExpressLoras { get; set; } = new();
    // The single LoRA this tab offered before the stack: read once on launch to seed the list above when it
    // is empty, then written back as slot 1 so an older build opened after this one still finds its choice.
    public string H3ExpressLora { get; set; } = string.Empty;
    public double H3ExpressLoraStrength { get; set; } = 1.0;
    // A story whose clip prompts were saved on an earlier run renders from them instead of the clip writer.
    public bool H3ExpressReuseSavedPrompts { get; set; } = true;
    // 📐 Clip prompts written to the MiniMax H3 Singularity prompt-writing spec (six-section full-reference
    // prompts) instead of the researched/shipped writer.
    public bool H3ExpressSpecPrompts { get; set; }
    // Chained clips: each clip after the first in a story continues from the tail of the one before it
    // (H3 Motion Context — the latent, picture and sound, is carried across), so a story's clips play as one
    // seamless shot. PinFinish also pins the finish (upscale) pass to the previous clip's finished tail.
    public bool H3ExpressChainClips { get; set; } = true;
    public bool H3ExpressChainPinFinish { get; set; } = true;
    // Saved stories added to the STORIES list from 📚 Story prompts (by story hash), put back on the next launch.
    public List<string> H3ExpressLibraryStories { get; set; } = new();
    // The run's own cast: a photo per character replaces the portrait the story would otherwise get. Outfit
    // is what the photo shows, read by the vision model; OutfitSource is the photo it was read from.
    public string H3ExpressCast1Photo { get; set; } = string.Empty;
    public string H3ExpressCast1Sex { get; set; } = "Male";
    public string H3ExpressCast1Outfit { get; set; } = string.Empty;
    public string H3ExpressCast1OutfitSource { get; set; } = string.Empty;
    public string H3ExpressCast2Photo { get; set; } = string.Empty;
    public string H3ExpressCast2Sex { get; set; } = "Female";
    public string H3ExpressCast2Outfit { get; set; } = string.Empty;
    public string H3ExpressCast2OutfitSource { get; set; } = string.Empty;
    // Off: the cast wears the story's saved wardrobe. On: their own clothes, and saved clips are re-dressed.
    public bool H3ExpressCastOwnClothes { get; set; }
    // The text-to-image graph a character with no photo of the user's is photographed with — a CastPhotoWorkflows
    // engine key: krea2spicy, ideogram, qwen or klein. The sheet is still built from that photo by Qwen-Image-Edit.
    public string H3ExpressCastPhotoEngine { get; set; } = "krea2spicy";

    // Seed Upscale tab: the folder its scan starts in. Empty means "the H3 4-Step output folder", which is
    // where the drafts it upscales are written.
    public string SeedUpscaleFolder { get; set; } = string.Empty;

    // H3 Batch Upscale tab: the folder its scan starts in. Empty means the video output folder.
    public string H3BatchUpscaleFolder { get; set; } = string.Empty;

    // H3 Batch Upscale settings
    public H3BatchUpscaleSettings H3BatchUpscale { get; set; } = new H3BatchUpscaleSettings();

    // Character Swap tab (Openjutsu's MiniMax H3 one-click swap): the last choices on the page.
    public CharacterSwapSettings CharacterSwap { get; set; } = new CharacterSwapSettings();

    // Remake tab (Viggle Remake on MiniMax H3): the last choices on the page.
    public RemakeSettings Remake { get; set; } = new RemakeSettings();

    // FFLF tab (story beats chained first-frame/last-frame through the ErosMax 2-Pass graph): the last choices on the page.
    public H3FflfSettings H3Fflf { get; set; } = new H3FflfSettings();

    // ✨ Extra direction for the FFLF story writer: every direction used is kept here (newest first), shared by the
    // FFLF, 🥋 Action and 🥷 Martial tabs, and offered in the drop-down under the story box. Null until first seeded.
    public List<StoryDirectionPreset>? StoryDirections { get; set; }

    // 🗑 Extra directions removed from the drop-down (✕, or pushed off the end of the list), newest first — kept so
    // they can be restored or deleted for good from the 🕘 history under the drop-down.
    public List<StoryDirectionPreset> DeletedStoryDirections { get; set; } = new();

    // 🥋 Action tab (the FFLF chain with the Action Director workflow's nine combat LoRA presets and a fight director).
    public H3ActionSettings H3Action { get; set; } = new H3ActionSettings();

    // 🥷 Martial tab (the FFLF chain rendered through the MiniMax H3 martial-arts workflow: wushu LoRA stack,
    // reference pictures, keyframe guides, two-stage refine with the 3D latent upscaler).
    public H3MartialSettings H3Martial { get; set; } = new H3MartialSettings();

    // Video Generator header 🔊/🔇: silences every preview player in the window.
    public bool VideoPreviewsMuted { get; set; }

    // Painter (WAN 2.2 LightX2V) workflow model names — adjust to match your ComfyUI server
    public string PainterHighNoiseModel { get; set; } = @"wan\wan2.2_i2v_high_noise_14B_Q8_0.gguf";
    public string PainterLowNoiseModel { get; set; } = @"wan\wan2.2_i2v_low_noise_14B_Q8_0.gguf";

    // Prompt2Json save directory for image analysis
    public string Prompt2JsonSaveDirectory { get; set; } = string.Empty;

    // Default prompts
    public string DefaultImagePrompt { get; set; } = string.Empty;
    public string DefaultVideoPrompt { get; set; } = string.Empty;
    public string DefaultNegativePrompt { get; set; } = string.Empty;

    // LM Studio helper properties for UI binding (parsed from LMStudioSettings.BaseUrl)
    public string LMStudioServer
    {
        get => LMStudioSettings.ParseBaseUrl(LMStudioSettings?.BaseUrl).Host;
        set
        {
            LMStudioSettings ??= new LMStudioSettings();
            var (_, port) = LMStudioSettings.ParseBaseUrl(LMStudioSettings.BaseUrl);
            LMStudioSettings.BaseUrl = LMStudioSettings.BuildBaseUrl(value, port);
        }
    }

    public string LMStudioPort
    {
        get => LMStudioSettings.ParseBaseUrl(LMStudioSettings?.BaseUrl).Port;
        set
        {
            LMStudioSettings ??= new LMStudioSettings();
            var (host, _) = LMStudioSettings.ParseBaseUrl(LMStudioSettings.BaseUrl);
            LMStudioSettings.BaseUrl = LMStudioSettings.BuildBaseUrl(host, value);
        }
    }

    /// <summary>Saved LM Studio server URLs (most-recent first), surfaced for UI binding.</summary>
    public List<string> LMStudioServerHistory => LMStudioSettings?.ServerHistory ?? new List<string>();

    /// <summary>Friendly name of the default LLM server, for UI binding.</summary>
    public string LMStudioServerName
    {
        get => LMStudioSettings?.DefaultProfile?.Name ?? string.Empty;
        set
        {
            LMStudioSettings ??= new LMStudioSettings();
            LMStudioSettings.EnsureProfiles();
            var profile = LMStudioSettings.DefaultProfile;
            if (profile != null) profile.Name = (value ?? string.Empty).Trim();
        }
    }

    /// <summary>Friendly name of the default LLM model, for UI binding.</summary>
    public string LMStudioModelName
    {
        get => LMStudioSettings?.DefaultProfile?.ModelName ?? string.Empty;
        set
        {
            LMStudioSettings ??= new LMStudioSettings();
            LMStudioSettings.EnsureProfiles();
            var profile = LMStudioSettings.DefaultProfile;
            if (profile != null) profile.ModelName = (value ?? string.Empty).Trim();
        }
    }

    /// <summary>Where image analysis is currently sent, e.g. "Alien Box (http://alien:8080) · Qwen2.5-VL 7B".</summary>
    public string LlmTargetDescription => LMStudioSettings?.DescribeTarget() ?? string.Empty;

    // Selected model for binding to the ComboBox
    public string SelectedModel
    {
        get => LMStudioSettings?.SelectedModel ?? string.Empty;
        set
        {
            if (LMStudioSettings != null)
            {
                LMStudioSettings.SelectedModel = value;
            }
        }
    }
}

public class SavedCameraPrompt
{
    public string Name { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
    public string Icon { get; set; } = "💾";
}

/// <summary>One LoRA on ⚡ H3 Express's stack — the sibling of <see cref="MiniMaxI2VLora"/>, kept separate
/// because the two tabs persist their stacks under their own keys and neither should move the other's.</summary>
public class H3ExpressLoraChoice
{
    /// <summary>As ComfyUI names it, relative to the loras root — e.g. <c>H3/H3_Combat_V2.safetensors</c>.</summary>
    public string Name { get; set; } = string.Empty;

    public double Strength { get; set; } = 1.0;
}

/// <summary>One LoRA on 🌀 MiniMax I2V's stack: what to load, and at what model strength. Strength 0 leaves
/// it out of the submitted graph altogether rather than loading it as a no-op.</summary>
public class MiniMaxI2VLora
{
    /// <summary>As ComfyUI names it, relative to the loras root — e.g. <c>H3/H3_Combat_V2.safetensors</c>.</summary>
    public string Name { get; set; } = string.Empty;

    public double Strength { get; set; } = 1.0;
}

// ── 🎬 H3 Video Editor settings ────────────────────────────────────────────────────────────────
/// <summary>H3 Video Editor: settings for the timeline-based video editor with drag-drop clips.</summary>
public class H3VideoEditorSettings
{
    // Generation engine settings
    public string Preset { get; set; } = "vanilla";
    public string Attention { get; set; } = "comfy_kitchen";
    public string SparseAttention { get; set; } = "none";
    public bool Spectrum { get; set; }
    public string TurboLoader { get; set; } = "off";
    public string TurboLora { get; set; } = string.Empty;
    public double TurboStrength { get; set; } = 1.0;
    public int Steps { get; set; } = 20;
    public string Sampler { get; set; } = "res_multistep";
    public string Scheduler { get; set; } = "simple";
    public int ShiftVideo { get; set; } = 12;
    public int ShiftAudio { get; set; } = 3;

    /// <summary>The 💎 All-In-One Ultra preset's dials — the same card as 🌀 MiniMax I2V's, kept separately
    /// so tuning one tab does not move the other.</summary>
    public MiniMaxI2VUltraOptions Ultra { get; set; } = new();

    /// <summary>The 🌹 ErosMax 2-Pass preset's dials — the same card as 🌀 MiniMax I2V's, kept separately.
    /// Its canvas, length, seed and Continue switch are the editor's, per clip.</summary>
    public MiniMaxI2VTwoPassOptions TwoPass { get; set; } = new();

    // Upscale settings
    public double UpscaleFactor { get; set; } = 2.0;
    public double RefineAmount { get; set; } = 0.2;
    public int CRF { get; set; } = 19;
    public bool Crossfade { get; set; } = true;
    public int CrossfadeFrames { get; set; }
    public bool LevelLock { get; set; } = true;
    public int LevelLockFrames { get; set; } = 12;
    public bool LevelLockFlicker { get; set; } = true;
    public bool AudioDeclick { get; set; }

    // Timeline settings
    public double DefaultClipDuration { get; set; } = 10.0;
    public bool ChainClips { get; set; } = true;
    public string AspectRatio { get; set; } = "16:9 (Widescreen)";
    public double Megapixels { get; set; } = 0.5;

    // Reference image slots (paths)
    public string Picture1Path { get; set; } = string.Empty;
    public string Picture2Path { get; set; } = string.Empty;
    public string Picture3Path { get; set; } = string.Empty;
    public string Picture4Path { get; set; } = string.Empty;

    // Project folder
    public string ProjectFolder { get; set; } = string.Empty;
    public string LastBrowseFolder { get; set; } = string.Empty;

    // Story Mode settings
    public bool StoryModeEnabled { get; set; }
    public double TargetDurationSeconds { get; set; } = 30.0;
    public string CastPhotoEngine { get; set; } = "krea2spicy";
    public bool AutoGenerateCast { get; set; } = true;
    /// <summary>Story mode: turn each generated cast photo into an H3 character sheet (Fizgig H3 Still nodes).</summary>
    public bool GenerateCharacterSheets { get; set; } = true;
    /// <summary>Story mode's clip prompt writer: "h3-rewriter" (an LLM writes each beat to the official H3
    /// format) or "template" (the code template).</summary>
    public string StoryPromptWriter { get; set; } = "h3-rewriter";
    /// <summary>Story mode renders an empty location plate per place and sends it with the clips set there.</summary>
    public bool StoryLocationPlates { get; set; } = true;
    public string LastStoryFolder { get; set; } = string.Empty;

    // Custom presets saved by the user
    public List<H3VideoEditorCustomPreset> CustomPresets { get; set; } = new();

    // Timeline state for crash recovery - auto-saved after every change
    public List<H3TimelineClipState> TimelineClips { get; set; } = new();
    public string CurrentPromptText { get; set; } = string.Empty;
}

/// <summary>Serializable state for a timeline clip, used for crash recovery.</summary>
public class H3TimelineClipState
{
    public int Index { get; set; }
    public string Prompt { get; set; } = string.Empty;
    public double DurationSeconds { get; set; } = 5.0;
    public string OutputPath { get; set; } = string.Empty;
    public string ThumbnailPath { get; set; } = string.Empty;
    public string State { get; set; } = "Pending"; // Pending, Queued, Rendering, Rendered, Failed
    public bool UseMotionContext { get; set; } = true;
    public string ContextLatentFolder { get; set; } = string.Empty;

    // 🌹 2-Pass: the first-pass preview, the prompt and seed it was made with
    public string PreviewPath { get; set; } = string.Empty;
    public string PreviewedPrompt { get; set; } = string.Empty;
    public long Seed { get; set; }
    public string PreviewGuidePath { get; set; } = string.Empty;
    public string LocationPlatePath { get; set; } = string.Empty;
    public int LocationPictureIndex { get; set; }
}

/// <summary>A user-saved, named preset for the H3 Video Editor: the engine it renders through and every dial,
/// model and LoRA of that engine at the moment it was saved.</summary>
public class H3VideoEditorCustomPreset
{
    public const string ClassicEngine = "classic";
    public const string UltraEngine = "ultra";
    public const string TwoPassEngine = "twopass";

    public string Name { get; set; } = string.Empty;

    /// <summary>"classic" (the editor's chain graph), "ultra" (💎 card) or "twopass" (🌹 card).</summary>
    public string Engine { get; set; } = ClassicEngine;

    /// <summary>The 💎 card's dials (models, LoRAs, sampling) when <see cref="Engine"/> is "ultra".</summary>
    public MiniMaxI2VUltraOptions? Ultra { get; set; }

    /// <summary>The 🌹 card's dials (models, LoRA rows, RefMods, sampling) when <see cref="Engine"/> is "twopass".</summary>
    public MiniMaxI2VTwoPassOptions? TwoPass { get; set; }

    // Classic engine
    public string Model { get; set; } = string.Empty;
    public string Attention { get; set; } = "comfy_kitchen";
    public string SparseAttention { get; set; } = "none";
    public bool Spectrum { get; set; }
    public string TurboLoader { get; set; } = "off";
    public string TurboLora { get; set; } = string.Empty;
    public double TurboStrength { get; set; } = 1.0;
    public int Steps { get; set; } = 20;
    public string Sampler { get; set; } = "res_multistep";
    public string Scheduler { get; set; } = "simple";
    public int ShiftVideo { get; set; } = 12;
    public int ShiftAudio { get; set; } = 3;
    public double UpscaleFactor { get; set; } = 2.0;
    public double RefineAmount { get; set; } = 0.2;
    public int CRF { get; set; } = 19;
    public bool Crossfade { get; set; } = true;
    public bool LevelLock { get; set; } = true;
}

// ── H3 Batch Upscale settings ─────────────────────────────────────────────────────────────────
/// <summary>H3 Batch Upscale: settings for batch latent upscaling of H3 preview videos.</summary>
public class H3BatchUpscaleSettings
{
    public double UpscaleFactor { get; set; } = 2.0;
    public double RefineAmount { get; set; } = 0.2;
    public int ShiftVideo { get; set; } = 12;
    public int ShiftAudio { get; set; } = 3;
    public int Crf { get; set; } = 19;
}

public class CharacterSwapSettings
{
    public bool Advanced { get; set; }
    public string Resolution { get; set; } = "736p";
    public double ClipSeconds { get; set; } = 6;
    public int MotionSize { get; set; } = 512;
    public string Margin { get; set; } = "Normal";
    public bool HatFix { get; set; }
    public bool NoLipSync { get; set; }
    public string Target { get; set; } = "person";
    /// <summary>"FromPicture" (the photo's outfit) or "KeepVideo" (only face and hair are replaced).</summary>
    public string Outfit { get; set; } = "FromPicture";
    public int Steps { get; set; } = 6;
    public string Model { get; set; } = string.Empty;
    public string Lora { get; set; } = string.Empty;
    public double LoraStrength { get; set; } = 1.0;
    public string LastVideoFolder { get; set; } = string.Empty;
}

public class RemakeSettings
{
    /// <summary>"Swap" (people and characters) or "Edit" (objects, setting, weather, light).</summary>
    public string Mode { get; set; } = "Swap";
    public int ShortEdge { get; set; } = 480;
    /// <summary>The 🎞 Remake tab's HD ×2: a 480 render lifted ×2 in latent space and refined.</summary>
    public bool LatentUpscale { get; set; } = true;
    public int Frames { get; set; } = 124;
    public double KeyframeUntil { get; set; } = 0.9;
    public string Model { get; set; } = string.Empty;
    public string LastVideoFolder { get; set; } = string.Empty;
    public string LastPhotoFolder { get; set; } = string.Empty;
}

/// <summary>The ⛓ FFLF tab: story beats rendered one after another through h3-erosmax-2pass.json, each beat
/// starting on the previous beat's last frame.</summary>
public class H3FflfSettings
{
    public const string DefaultModel = "h3-minimax/10Eros_Max_SingularityV2_PRISM2_PikaFlex_0.85_int8HQ.safetensors";
    public const string DefaultLora = "H3/minimax_h3_DMAD_4step_full_lora_avg_rank_39_bf16.safetensors";
    /// <summary>The CLIPLoader file h3-erosmax-2pass.json loads (node 15).</summary>
    public const string DefaultTextEncoder = "qwen3vl_32b_minimax_h3-w4a8_convrot.safetensors";

    public string InitialImagePath { get; set; } = string.Empty;
    public string BeatsText { get; set; } = string.Empty;
    /// <summary>The Yakkinator engine and voice new spoken lines are voiced with.</summary>
    public string YakEngine { get; set; } = "omnivoice";
    public string YakVoice { get; set; } = string.Empty;
    /// <summary>Written in front of every beat (style, place, who is who). Optional.</summary>
    public string StyleText { get; set; } = string.Empty;
    /// <summary>The space and light, written after the style in front of every beat. Optional.</summary>
    public string SettingText { get; set; } = string.Empty;
    /// <summary>The character's look, written after the setting in front of every beat. Optional.</summary>
    public string WardrobeText { get; set; } = string.Empty;
    /// <summary>The character picture the wardrobe was (or will be) read from.</summary>
    public string WardrobeImagePath { get; set; } = string.Empty;
    public double BeatSeconds { get; set; } = 5;
    public string AspectRatio { get; set; } = "16:9 (Widescreen)";
    public double FirstPassMegapixels { get; set; } = 0.3;
    public double FinalMegapixels { get; set; } = 1.0;
    public bool PreviewOnly { get; set; }
    public string DiffusionModel { get; set; } = DefaultModel;
    /// <summary>The text encoder (CLIPLoader <c>clip_name</c>) every beat is prompted through.</summary>
    public string TextEncoder { get; set; } = DefaultTextEncoder;
    public string Lora { get; set; } = DefaultLora;
    public double LoraStrength { get; set; } = 0.25;
    /// <summary>LoRAs stacked after <see cref="Lora"/>, on both passes.</summary>
    public List<H3FflfLoraRow> ExtraLoras { get; set; } = new();
    /// <summary>The graph each beat renders through: "erosmax" (h3-erosmax-2pass.json), "pikaflex"
    /// (PikaFlex + ReDiverse, 6-step LCM on the fl2va model — FlipPix.UI PikaFlexGraph) or "longform" (the whole
    /// story as one Context-Loop chain — FlipPix.UI LongFormGraph).</summary>
    public string BeatWorkflow { get; set; } = "erosmax";
    /// <summary>The PikaFlex workflow's single canvas, in megapixels (authored 0.6).</summary>
    public double PikaMegapixels { get; set; } = 0.6;
    /// <summary>The Long Form chain's single canvas, in megapixels (tested at 0.5: 960×544).</summary>
    public double LongFormMegapixels { get; set; } = 0.5;
    /// <summary>Sampler steps per Long Form beat (validated 20); 0 = the default.</summary>
    public int LongFormSteps { get; set; } = 20;
    /// <summary>PikaFlex's own files; empty = the authored file, found on the server under whatever name it has.</summary>
    public string PikaModel { get; set; } = string.Empty;
    public string PikaLora { get; set; } = string.Empty;
    public double PikaLoraStrength { get; set; } = 1.0;
    public string RediverseLora { get; set; } = string.Empty;
    public double RediverseStrength { get; set; } = 1.0;
    public int FirstPassSteps { get; set; } = 8;
    /// <summary>Anchor each beat's first frame on the image it starts from (MiniMaxH3AddGuide at frame 0).</summary>
    public bool LockFirstFrame { get; set; } = true;
    /// <summary>Send the initial image with every beat as the character reference, not only the last frame.</summary>
    public bool KeepInitialReference { get; set; } = true;
    /// <summary>Send the references at full size (<c>ref_image_size: max</c>) instead of scaled to the first-pass canvas.</summary>
    public bool MaxFidelityReferences { get; set; } = true;
    /// <summary>Put the opening image's face back on each beat's last frame before the next beat starts on it.</summary>
    public bool RepairHandoffFace { get; set; } = true;
    /// <summary>Denoise of that repair (Qwen Edit 2511 on the face crop): 1.0, or 0.89 to keep the expression closer.</summary>
    public double FaceRepairStrength { get; set; } = 1.0;
    /// <summary>✨ Face refine: run H3 FaceRefine Plus on every beat as it lands (needs the ComfyUI-H3-FaceRefine
    /// and ComfyUI-H3-FaceRefine-Plus node packs).</summary>
    public bool FaceRefine { get; set; }
    /// <summary>Denoise of that refine: 0.30 (the Plus pack's default) or 0.15 (light).</summary>
    public double FaceRefineStrength { get; set; } = 0.30;
    public bool JoinWhenDone { get; set; } = true;
    public string LastPhotoFolder { get; set; } = string.Empty;
    /// <summary>The story in the FFLF story library the tab had open, put back on the next launch.</summary>
    public string ActiveStoryId { get; set; } = string.Empty;
    /// <summary>✨ Story engine: the story pasted or loaded, how many beats to cut it into, which writer
    /// ("settings", "local" or "deepseek") and whether it writes spoken lines.</summary>
    public string StoryEngineText { get; set; } = string.Empty;
    public int StoryEngineBeats { get; set; } = 8;
    public string StoryEngineWriter { get; set; } = "settings";
    public bool StoryEngineDialogue { get; set; } = true;
    /// <summary>⏱ Dynamic beat time: the writer picks each beat's length instead of every beat being BeatSeconds.</summary>
    public bool StoryEngineDynamicBeats { get; set; }
    /// <summary>✨ Extra direction: how the writer should treat the story (e.g. "rewrite it as a brutal fight").</summary>
    public string StoryEngineDirection { get; set; } = string.Empty;
    /// <summary>The vision model's description of the opening image, and the image it was made from
    /// ("path|last-write ticks"). It names the cast A, B, C — the letters the beats and the character sheets use.</summary>
    public string OpeningImageDescription { get; set; } = string.Empty;
    public string OpeningImageDescriptionFor { get; set; } = string.Empty;
    /// <summary>🧾 One character sheet per person in the opening image, sent with every beat.</summary>
    public bool CharacterSheets { get; set; } = true;
    /// <summary>The image-edit model that draws them: "qwen21" (Qwen Image 2.1 Edit), "klein" (Flux2 Klein 9B) or "fibo2".</summary>
    public string CharacterSheetEngine { get; set; } = "qwen21";
    /// <summary>The sheets made for <see cref="CharacterSheetsFor"/> (same key as the description).</summary>
    public List<FflfCharacterSheetEntry> CharacterSheetList { get; set; } = new();
    public string CharacterSheetsFor { get; set; } = string.Empty;
    /// <summary>📒 Recipes: named snapshots of everything a clip is rendered with, to put back later.</summary>
    public List<FflfRecipe> Recipes { get; set; } = new();
}

/// <summary>
/// A 📒 recipe on the ⛓ FFLF tabs: everything a clip is rendered with — model, text encoder, LoRAs and their
/// strengths, steps, canvas, length, the likeness options and the seed — under a name, so a combination that
/// worked can be put back and rendered again. The story (beats, images) is not part of it.
/// </summary>
public class FflfRecipe
{
    public string Name { get; set; } = string.Empty;
    public DateTime Saved { get; set; } = DateTime.Now;
    public string DiffusionModel { get; set; } = string.Empty;
    public string TextEncoder { get; set; } = string.Empty;
    public string Lora { get; set; } = string.Empty;
    public double LoraStrength { get; set; }
    public List<H3FflfLoraRow> ExtraLoras { get; set; } = new();
    public int FirstPassSteps { get; set; } = 8;
    public double BeatSeconds { get; set; } = 5;
    public string AspectRatio { get; set; } = string.Empty;
    public double FirstPassMegapixels { get; set; } = 0.3;
    public double FinalMegapixels { get; set; } = 1.0;
    public bool PreviewOnly { get; set; }
    public bool LockFirstFrame { get; set; } = true;
    public bool KeepInitialReference { get; set; } = true;
    public bool MaxFidelityReferences { get; set; } = true;
    public bool RepairHandoffFace { get; set; } = true;
    public double FaceRepairStrength { get; set; } = 1.0;
    public bool FaceRefine { get; set; }
    public double FaceRefineStrength { get; set; } = 0.30;
    public long Seed { get; set; }
    /// <summary>The beat workflow ("erosmax" / "pikaflex" / "longform"); empty in recipes saved before there was a choice (= ErosMax).</summary>
    public string BeatWorkflow { get; set; } = string.Empty;
    public double PikaMegapixels { get; set; } = 0.6;
    public double LongFormMegapixels { get; set; } = 0.5;
    /// <summary>0 in recipes saved before the dial existed: the page's steps stay.</summary>
    public int LongFormSteps { get; set; }
    public string PikaModel { get; set; } = string.Empty;
    public string PikaLora { get; set; } = string.Empty;
    public double PikaLoraStrength { get; set; } = 1.0;
    public string RediverseLora { get; set; } = string.Empty;
    public double RediverseStrength { get; set; } = 1.0;
    /// <summary>What a tab built on FFLF (🥋 Action, 🥷 Martial) adds — its own dials, as JSON.</summary>
    public string TabJson { get; set; } = string.Empty;
    public override string ToString() => Name;
}

/// <summary>One extra LoRA on the ⛓ FFLF tab, stacked after the main one.</summary>
public class H3FflfLoraRow
{
    public bool On { get; set; } = true;
    public string Name { get; set; } = string.Empty;
    public double Strength { get; set; } = 0.5;
}

/// <summary>A saved ✨ extra direction for the FFLF story writer: a short name for the drop-down and the text.</summary>
public class StoryDirectionPreset
{
    public string Name { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    /// <summary>When it went into the 🗑 deleted-directions history; null while it is in the drop-down.</summary>
    public DateTime? Deleted { get; set; }
    public override string ToString() => Name;
}

/// <summary>One person's character sheet on the ⛓ FFLF tab: their letter, who they are in the opening image, the file.</summary>
public class FflfCharacterSheetEntry
{
    public string Letter { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
}

/// <summary>The 🥋 Action tab: everything the ⛓ FFLF tab keeps, plus the combat preset, the LoRA mix, the cast
/// photos and the story the fight director was given.</summary>
public class H3ActionSettings : H3FflfSettings
{
    /// <summary>0–8, a row of <see cref="H3CombatPreset.All"/>.</summary>
    public int Preset { get; set; } = H3CombatPreset.DefaultNumber;
    /// <summary>Off: the preset sets the five strengths. On: the five below do.</summary>
    public bool ManualMix { get; set; }
    public double CombatStrength { get; set; } = 0.65;
    public double WeaponStrength { get; set; }
    public double GunFuStrength { get; set; }
    public double MotionStrength { get; set; }
    public double FightFlowStrength { get; set; } = 0.65;
    /// <summary>Run the refine pass on the workflow's weaker second-pass mix instead of the first-pass one.</summary>
    public bool SoftenRefine { get; set; } = true;
    /// <summary>Optional photos of the two fighters, sent with every beat as extra references.</summary>
    public string FighterAPath { get; set; } = string.Empty;
    public string FighterBPath { get; set; } = string.Empty;
    /// <summary>The story or idea handed to the fight director.</summary>
    public string StoryIdea { get; set; } = string.Empty;
    public int BeatCount { get; set; } = 4;
    /// <summary>"turbo" (er_sde · sgm_uniform, as FFLF) or "authored" (res_multistep · simple, the workflow's own).</summary>
    public string Sampling { get; set; } = "turbo";
}

/// <summary>One row of the 🥷 Martial tab's LoRA stack.</summary>
public class H3MartialLoraRow
{
    public bool On { get; set; } = true;
    public string Name { get; set; } = string.Empty;
    public double Strength { get; set; } = 1.0;
    /// <summary>Also applied on the refine (second) pass.</summary>
    public bool OnRefine { get; set; } = true;
}

/// <summary>A picture sent with every beat as a reference, with what it shows ("the black tactical outfit").</summary>
public class H3MartialReference
{
    public string Path { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
}

/// <summary>A keyframe pinned inside one beat (MiniMaxH3AddGuide at a frame index).</summary>
public class H3MartialGuide
{
    public string Path { get; set; } = string.Empty;
    /// <summary>1-based beat the keyframe belongs to.</summary>
    public int Beat { get; set; } = 1;
    /// <summary>Where in that beat, in seconds.</summary>
    public double Seconds { get; set; } = 2.5;
}

/// <summary>The 🥷 Martial tab: everything the ⛓ FFLF tab keeps, plus the martial workflow's model plumbing,
/// LoRA stack, references, keyframes and refine settings. The defaults are the authored workflow's
/// (02_MiniMax_H3martial: 0.8 MP first pass, 8 steps, 1.2 MP refine, 10 s = 243 frames).</summary>
public class H3MartialSettings : H3FflfSettings
{
    // The authored "MiniMax-H3-int8" is not published under that name; the wushu LoRAs were trained on fl2va.
    public const string DefaultMartialModel = "h3-minimax/minimax_h3_fl2va_pruned_int8_convrot.safetensors";
    public new const string DefaultTextEncoder = H3FflfSettings.DefaultTextEncoder;
    public const string DefaultTriggers = "wushu_action, camera motion,";

    public H3MartialSettings()
    {
        BeatSeconds = 10;
        FirstPassMegapixels = 0.8;
        FinalMegapixels = 1.2;
        DiffusionModel = DefaultMartialModel;
        Lora = string.Empty;
        LoraStrength = 0;
        FirstPassSteps = 8;
        MaxFidelityReferences = false;   // the workflow's ref_image_size: match
    }

    /// <summary>Empty: the refine pass runs on <see cref="H3FflfSettings.DiffusionModel"/>.</summary>
    public string RefineModel { get; set; } = string.Empty;
    /// <summary>Null until the tab first saves: the authored stack is offered.</summary>
    public List<H3MartialLoraRow>? Loras { get; set; }
    public List<H3MartialReference> References { get; set; } = new();
    public List<H3MartialGuide> Guides { get; set; } = new();
    public string Triggers { get; set; } = DefaultTriggers;
    public string Attention { get; set; } = "comfy kitchen attention";
    public double RefineStrength { get; set; } = 0.6;
    public int RefineSteps { get; set; } = 10;
    public bool RtxUpscale { get; set; }
    public double RtxScale { get; set; } = 2.0;
}
