namespace AIHub.Services;

public enum ScenarioNavigationKind { Direction, Group, Scenario }

public sealed record ScenarioNavigationNode(
    string Id, ScenarioNavigationKind Kind, string? ParentId,
    string TitleKey, string DescriptionKey, string Icon,
    bool IsAvailable, string EntryTargetId,
    IReadOnlyList<string> Tags, IReadOnlyList<string> RelatedIds, bool IsPlaceholder = false);

public sealed record ScenarioNavigationTag(string Id, string TitleKey, string DescriptionKey, string TargetId);

/// <summary>Canonical user navigation. IDs are independent of translated labels and storage paths.</summary>
public static class ScenarioNavigationCatalog
{
    public const string Creation = "creation";
    public const string Analysis = "analysis";
    public const string Experiments = "experiments";
    public const string Utilities = "processing_utilities";
    public const string OneC = "onec";
    public const string VisualConstructor = "visual_constructor";
    public const string GameSounds = "game_sounds";
    public const string GameCreation = "creation_games";
    public const string ThrowingGames = "throwing_games";
    public const string ThrowingGamesWorldSetup = "throwing_games_world_setup";
    public const string ThrowingGamesWorldExpansion = "throwing_games_world_expansion";
    public const string ThrowingGamesPerspective = "throwing_games_perspective";
    public const string ThrowingGamesRefine = "throwing_games_refine";
    public const string ThrowingGamesTerrain = "throwing_games_terrain";
    public const string ThrowingGamesCollision = "throwing_games_collision";
    public const string ThrowingGamesSidePlaneSuggestion = "throwing_games_side_plane_suggestion";
    public const string ThrowingGamesSideAssembly = "throwing_games_side_assembly";
    public const string ThrowingGamesSideRepair = "throwing_games_side_repair";
    public const string ThrowingGamesSidePlacement = "throwing_games_side_placement";
    public const string ThrowingGamesSideFloorEdges = "throwing_games_side_floor_edges";
    public const string ThrowingGamesObjectZones = "throwing_games_object_zones";
    public const string ThrowingGamesProjectile = "throwing_games_projectile";
    public const string ThrowingGamesLauncher = "throwing_games_launcher";
    public const string ThrowingGamesCannon = "throwing_games_cannon";
    public const string ThrowingGamesRoundTarget = "throwing_games_round_target";
    public const string ThrowingGamesParts = "throwing_games_parts";
    public const string ThrowingGamesIntegratedStand = "throwing_games_integrated_stand";
    public const string ThrowingGamesCamera = "throwing_games_camera";
    public const string ThrowingGamesAudio = "throwing_games_audio";
    public const string ThrowingGamesStartScreen = "throwing_games_start_screen";
    public const string ThrowingGamesExport = "throwing_games_export";
    public const string ThrowingGamesPlay = "throwing_games_play";
    public const string ThrowingGamesExample = "throwing_games_example";
    public const string ThrowingGamesCalibration = "throwing_games_calibration";
    public const string ThrowingGamesCalibrationGravity = "throwing_games_calibration_gravity";
    public const string ThrowingGamesCalibrationShot = "throwing_games_calibration_shot";
    public const string ThrowingGamesDirectedShot = "throwing_games_directed_shot";
    public const string ThrowingGamesTargetShot = "throwing_games_target_shot";
    public const string ThrowingGamesExpansionWishes = "throwing_games_expansion_wishes";
    public const string ThrowingGamesLayoutHistory = "throwing_games_layout_history";
    public const string VibeCoding = "creation_vibe_coding";
    public const string SpeechAssets = "speech_assets";
    public const string SoundWorkshop = "sound_workshop";
    public const string Literary = "literary";
    public const string Images = "image_analysis";
    public const string ImageLayers = "image_layers";
    public const string Sandbox = "uncertainty";
    public const string NeuroConstructor = "neuro_constructor";
    public const string Finance = "finance";
    public const string Capture = "screen_capture";
    public const string Island = "nabyscape_island";
    public const string MailHub = "smart_mail_hub";
    public const string ImageGeneration = "image_generation";
    public const string ProfessionalImage = "professional_image";
    public const string CharacterCards = "character_cards_2d";
    public const string Graphics3D = "creation_graphics_3d";
    public const string Character3D = "character_3d";
    public const string VisualScenario = "visual_scenario";
    public const string AnimatedAssets = "animated_assets";
    public const string VideoGeneration = "video_generation";
    public const string SongClip = "song_clip";
    public const string VideoRepair = "video_repair";
    public const string Shorts = "shorts";
    public const string VectorGeneration = "vector_generation";
    public const string VectorEditor = "vector_editor";
    public const string ImageUtility = "image_utility";
    public const string Collage = "collage";
    public const string Music = "music";
    public const string MusicLoraTraining = "music_lora_training";
    public const string Publisher = "github_vk_publisher";
    public const string RagBooks = "rag_book_preparation";
    public const string CharacterKnowledge = "character_knowledge";
    public const string CharacterLibrary = "character_library";
    public const string Metadata = "file_metadata";
    public const string LyricVideo = "music_video";
    public const string PhotoNarrator = "photo_narrator";
    public const string VideoEditor = "video_editor";
    public const string VideoUpscale = "video_upscale";
    public const string VideoConverter = "video_converter";
    public const string MaterialLinks = "material_links";
    public const string BookConversion = "text_to_book";
    public const string OfficeReader = "office_reader";
    public const string OfficeEditor = "office_editor";
    public const string Dictation = "voice_input";
    public const string LetItOut = "let_it_out";
    public const string LivingArcade = "living_arcade";
    public const string ExternalAgents = "external_agents";

    public static IReadOnlyList<ScenarioNavigationNode> Nodes { get; } = Array.AsReadOnly<ScenarioNavigationNode>(
    [
        Node(Creation, ScenarioNavigationKind.Direction, null, "Navigation.Creation", "Navigation.CreationHint", "create"),
        Node(Analysis, ScenarioNavigationKind.Direction, null, "Navigation.Analysis", "Navigation.AnalysisHint", "analyze"),
        Node(Experiments, ScenarioNavigationKind.Direction, null, "Navigation.Experiments", "Navigation.ExperimentsHint", "experiment"),
        Node(Utilities, ScenarioNavigationKind.Direction, null, "Navigation.Utilities", "Navigation.UtilitiesHint", "tools", tags: ["audio_convert", "audio_shell", "background_pause", "component_audit", "local_storage", "pc_inspector", "stand_checks", "voluntary_reports", "header_resources", "voice_notifications"]),
        Node("utilities_audio", ScenarioNavigationKind.Group, Utilities, "SpeechAssets.Group", "", "tools"),
        Node(SpeechAssets, ScenarioNavigationKind.Scenario, "utilities_audio", "SpeechAssets.Title", "SpeechAssets.Description", "tools", tags: ["speech_assets"]),
        Node(SoundWorkshop, ScenarioNavigationKind.Scenario, "utilities_audio", "SoundWorkshop.Title", "SoundWorkshop.Description", "tools",
            tags: [SoundWorkshop, "workshop_notes", "workshop_character", "workshop_rhythm", "workshop_repair", "workshop_mix"], related: [Music]),
        Node(MusicLoraTraining, ScenarioNavigationKind.Scenario, "utilities_audio", "Music.Training.Title", "Music.Training.Description", "tools",
            tags: [MusicLoraTraining], related: [Music]),
        Node("utilities_text", ScenarioNavigationKind.Group, Utilities, "BookConverter.Group", "", "tools"),
        Node(OfficeReader, ScenarioNavigationKind.Scenario, "utilities_text", "Reader.Entry", "Reader.Description", "tools", tags: ["office_reader", "office_reader_ai", "office_reader_speech", "office_reader_translation", "office_document_summary"]),
        Node(MailHub, ScenarioNavigationKind.Scenario, "utilities_text", "MailHub.Title", "MailHub.Description", "tools"),
        Node(OfficeEditor, ScenarioNavigationKind.Scenario, "utilities_text", "OfficeEditor.Entry", "OfficeEditor.Description", "tools", tags: ["office_editor", "office_editor_capture", "office_editor_project", "office_project_sheets", "office_project_journals", "office_workbook_formulas", "office_book_editing", "office_slide_editing","office_paragraph_translation", "office_document_summary", "office_selection_actions", "office_editor_web_search", "office_special_characters", "office_symbol_suggestions"]),
        Node(Dictation,ScenarioNavigationKind.Scenario,"utilities_text","Dictation.Title","Dictation.Help","tools",tags:["voice_input"]),
        Node(BookConversion, ScenarioNavigationKind.Scenario, "utilities_text", "BookConverter.Title", "BookConverter.Description", "tools",
            tags: ["text_to_book", "book_merge", "book_shell", "book_view", "book_editor", "book_smart", "book_logs"], related: [RagBooks]),
        Node("utilities_knowledge", ScenarioNavigationKind.Group, Utilities, "RagBooks.Group", "", "tools"),
        Node(ExternalAgents, ScenarioNavigationKind.Scenario, "utilities_knowledge", "ExternalAgents.Title", "ExternalAgents.Description", "external-agents", tags: ["external_agents", "external_agent_activity", "codex_plugin_update"]),
        Node(RagBooks, ScenarioNavigationKind.Scenario, "utilities_knowledge", "RagBooks.Title", "RagBooks.Description", "tools",
            tags: ["rag_books", "rag_lexicon", "stress_tables"], related: []),
        Node(CharacterKnowledge, ScenarioNavigationKind.Scenario, "utilities_knowledge",
            "CharacterKnowledge.Title", "CharacterKnowledge.Description", "tools",
            tags: ["character_knowledge", "character_behavior_rules"]),
        Node(CharacterLibrary, ScenarioNavigationKind.Scenario, "utilities_knowledge",
            "Characters.ScenarioTitle", "Characters.Help", "tools", tags: ["character_library"], related: [Music, VideoGeneration, SongClip, Shorts, VisualScenario, AnimatedAssets]),
        Node(Metadata, ScenarioNavigationKind.Scenario, "utilities_knowledge", "Metadata.Title", "Metadata.Description", "tools",
            tags: ["file_metadata"], related: []),
        Node("utilities_publishing", ScenarioNavigationKind.Group, Utilities, "Publisher.Group", "Publisher.Description", "tools"),
        Node(Publisher, ScenarioNavigationKind.Scenario, "utilities_publishing", "Publisher.Title", "Publisher.Description", "tools",
            tags: ["github_releases", "vk_publishing", "publishing_queue"], related: []),
        Node("utilities_capture", ScenarioNavigationKind.Group, Utilities, "Capture.Group", "", "tools"),
        Node(Capture, ScenarioNavigationKind.Scenario, "utilities_capture", "Capture.Title", "Capture.Description", "analyze",
            tags: ["screenshot", "screen_capture", "gif_capture", "video_capture"], related: []),
        Node(Island, ScenarioNavigationKind.Scenario, "utilities_capture", "Island.Title", "Island.Description", "tools"),
        Node("utilities_images", ScenarioNavigationKind.Group, Utilities, "Navigation.Images", "", "tools"),
        Node("utilities_materials", ScenarioNavigationKind.Group, Utilities, "MaterialLinks.Group", "", "tools"),
        Node(MaterialLinks, ScenarioNavigationKind.Scenario, "utilities_materials", "MaterialLinks.Title", "MaterialLinks.Description", "tools",
            tags: ["material_links", "material_links_audio", "material_links_subtitles"], related: [VideoEditor, VideoConverter]),
        Node("utilities_video", ScenarioNavigationKind.Group, Utilities, "LyricVideo.Group", "", "tools"),
        Node(LyricVideo, ScenarioNavigationKind.Scenario, "utilities_video", "LyricVideo.Title", "LyricVideo.Description", "tools",
            tags: ["lyric_video", "matrix_rain", "video_rain_text", "video_external_song", "video_failure_report"], related: [Music]),
        Node(PhotoNarrator, ScenarioNavigationKind.Scenario, "utilities_video", "PhotoNarrator.Title", "PhotoNarrator.Description", "tools",
            tags: ["photo_narrator"], related: [VideoEditor, LyricVideo]),
        Node(VideoEditor, ScenarioNavigationKind.Scenario, "utilities_video", "VideoEditor.Title", "VideoEditor.Description", "tools",
            tags: ["video_editor", "video_narration", "video_subtitles", "video_svg", "video_external_song", "video_failure_report",
                "video_timeline_tools", "video_overlays", "video_effekseer", "video_gl_transitions", "video_motion_smoothing", "video_wan_alpha"], related: [VectorGeneration, Capture]),
        Node(VideoUpscale, ScenarioNavigationKind.Scenario, "utilities_video", "VideoUpscale.Title", "VideoUpscale.Description", "tools",
            tags: ["video_upscale", "video_upscale_preview", "video_upscale_chain", "video_upscale_deno", "video_upscale_kandinsky", "video_failure_report"], related: [VideoEditor]),
        Node(VideoConverter, ScenarioNavigationKind.Scenario, "utilities_video", "VideoConverter.Title", "VideoConverter.Description", "tools",
            tags: ["video_converter", "video_compression", "video_resolution", "video_failure_report"], related: [VideoUpscale, VideoEditor]),
        Node(ImageUtility, ScenarioNavigationKind.Scenario, "utilities_images", "ImageUtility.Title", "ImageUtility.Description", "tools",
            tags: ["image_resize", "image_upscale", "image_upscale_kandinsky", "image_redraw_realism", "image_convert", "image_batch", "image_shell"], related: [ImageGeneration]),
        Node(Collage, ScenarioNavigationKind.Scenario, "utilities_images", "Collage.Title", "Collage.Description", "tools",
            tags: ["collage", "collage_character_card"]),
        Node("creation_video", ScenarioNavigationKind.Group, Creation, "Navigation.Video", "", "create"),
        Node("creation_images", ScenarioNavigationKind.Group, Creation, "Navigation.Images", "", "create"),
        Node(Graphics3D, ScenarioNavigationKind.Group, Creation, "Navigation.Graphics3D", "", "cube"),
        Node(GameCreation, ScenarioNavigationKind.Group, Creation, "ThrowingGames.Group", "", "gamepad"),
        Node("creation_music", ScenarioNavigationKind.Group, Creation, "GameSounds.AudioGroup", "", "create"),
        Node("creation_literature", ScenarioNavigationKind.Group, Creation, "Navigation.Literature", "", "create"),
        Node(VibeCoding, ScenarioNavigationKind.Group, Creation, "OneC.Group", "", "create"),
        Node(ThrowingGames, ScenarioNavigationKind.Scenario, GameCreation, "ThrowingGames.Start.Title", "ThrowingGames.Start.Description", "gamepad",
            tags: [ThrowingGames, "throwing_realism", ThrowingGamesWorldSetup, ThrowingGamesPerspective, ThrowingGamesWorldExpansion,
                ThrowingGamesExpansionWishes, ThrowingGamesLayoutHistory, ThrowingGamesRefine, ThrowingGamesTerrain,
                ThrowingGamesCollision, ThrowingGamesSidePlaneSuggestion, ThrowingGamesSideAssembly, ThrowingGamesSideRepair, ThrowingGamesSidePlacement,
                ThrowingGamesSideFloorEdges, ThrowingGamesObjectZones, ThrowingGamesProjectile, ThrowingGamesLauncher, ThrowingGamesCannon,
                ThrowingGamesRoundTarget, ThrowingGamesParts, ThrowingGamesIntegratedStand, ThrowingGamesCamera, ThrowingGamesAudio,
                ThrowingGamesStartScreen, ThrowingGamesExport, ThrowingGamesPlay, ThrowingGamesCalibration,
                ThrowingGamesCalibrationGravity,
                ThrowingGamesCalibrationShot, ThrowingGamesDirectedShot, ThrowingGamesTargetShot]),
        Node(OneC, ScenarioNavigationKind.Scenario, VibeCoding, "OneC.Title", "OneC.Description", "create", tags: ["onec_assistance", "onec_projects", "onec_checks"]),
        Node(VisualConstructor, ScenarioNavigationKind.Scenario, VibeCoding, "VisualConstructor.Title", "VisualConstructor.Description", "create",
            tags: ["visual_constructor", "wpf_project", "build_exe", "constructor_forms", "constructor_transitions", "constructor_actions", "constructor_gemma", "constructor_preview_scale", "constructor_research"]),
        Node(VideoGeneration, ScenarioNavigationKind.Scenario, "creation_video", "VideoGeneration.Title", "VideoGeneration.Description", "create",
            tags: ["video_generation", "video_concept", "video_concept_ai", "video_development", "video_world", "video_assistant_warmup", "video_reference_prompts", "video_reference_realism", "video_storyboard", "video_preparation_export", "video_generator_plan", "video_h3_preparation", "video_generation_deno", "video_generation_deno_turbo", "deno_quality", "deno_motion", "deno_dense_finish", "deno_background", "video_external_song", "video_reference_descriptions", "video_generation_auto_continue", "video_failure_report"]),
        Node(SongClip, ScenarioNavigationKind.Scenario, "creation_video", "SongClip.Title", "SongClip.Description", "create", tags: ["song_clip", "song_clip_library", "pi_h3_dwd", "song_clip_deno", "song_clip_ultra", "song_clip_ultra_time", "song_clip_deno_turbo", "song_clip_scene_turbo", "song_clip_screenwriter", "song_clip_direction", "song_clip_cast", "song_clip_screenwriter_markdown", "song_clip_scene_timing", "song_clip_scene_merge", "song_clip_scene_references", "deno_quality", "deno_motion", "deno_dense_finish", "deno_light_detail", "deno_background", "song_clip_lip_sync", "song_clip_live_preview", "song_clip_frame_history", "song_clip_lightpro", "song_clip_lightpro_layers", "song_clip_lightpro_review", "song_clip_lightpro_solo", "song_clip_inspection", "song_clip_timing_highlight", "song_clip_generation_settings", "video_external_song", "video_reference_descriptions", "video_generation_auto_continue", "song_clip_kandinsky_export", "song_clip_intro", "song_clip_age18", "song_clip_credits", "video_failure_report"]),
        Node(VideoRepair, ScenarioNavigationKind.Scenario, "creation_video", "VideoRepair.Title", "VideoRepair.Description", "create",
            tags: [VideoRepair, "video_repair_track", "video_repair_variants", "video_repair_layers", "video_repair_surface"], related: [VideoEditor, SongClip, Shorts]),
        Node(Shorts, ScenarioNavigationKind.Scenario, "creation_video", "Shorts.Title", "Shorts.Description", "create", tags: ["shorts", "shorts_roulette", "shorts_screenwriter", "shorts_deno", "shorts_deno_turbo", "shorts_song_lip_sync", "shorts_live_preview", "video_external_song", "video_reference_descriptions", "video_generation_auto_continue", "video_failure_report"]),
        Node(Music, ScenarioNavigationKind.Scenario, "creation_music", "Music.Title", "Music.Description", "create",
            tags: ["music_preparation", "music_flash", "music_hybrid", "music_flash_preview", "music_flash_sound", "music_ace_ideas", "music_ace_retake", "music_score_plans", "music_score_editor", "music_score_sections", "music_midi", "music_melody", "music_wishes", "music_performers", "music_text_tools", "music_rhyme", "music_rhyme_creative", "music_player", "music_lyrics_sync", "music_status", "music_generation", "music_resing", "music_duration", "music_expert", "music_presets", "music_models", "music_formats", "music_metadata", "music_stems", "music_audio_cover", "music_audio_references", "music_audio_processing", "music_cover", "music_examples", "music_studio", "music_tuning", "music_diffrhythm", "music_heartmula", "music_model_remove", "music_poetry", "music_poetry_sessions", "music_poetry_assembly", "music_poetry_reasoning", "music_poetry_search", "music_lyrics_library", "music_lora"], related: []),
        Node(GameSounds, ScenarioNavigationKind.Scenario, "creation_music", "GameSounds.Title", "GameSounds.Description", "create",
            tags: ["game_sounds", "game_sound_layers", "game_sound_projects", "game_sound_export"], related: [Music, LivingArcade]),
        Node(ImageGeneration, ScenarioNavigationKind.Scenario, "creation_images", "Generation.Title", "Generation.Description", "create",
            tags: ["image_generation", "image_variation", "generation_history", "image_autosave", "generation_model_switch", "generation_model_remove", "prompt_spelling", "prompt_assistant", "image_reference", "image_metadata", "image_resize", "minimax_h3_image", "image_generation_warmup", "ideogram46"], related: [Images, CharacterCards]),
        Node(CharacterCards, ScenarioNavigationKind.Scenario, "creation_images", "Cards.Title", "Cards.Description", "create",
            tags: ["character_cards_2d", "character_wardrobe"], related: [ImageGeneration, VisualScenario, Character3D]),
        Node(Character3D, ScenarioNavigationKind.Scenario, Graphics3D, "Character3D.Title", "Character3D.Description", "cube",
            tags: [Character3D, "character_3d_views", "character_3d_variants", "character_3d_pose", "character_3d_render", "character_3d_shape", "character_3d_sculpt", "character_3d_wardrobe"],
            related: [CharacterCards, CharacterLibrary, ProfessionalImage]),
        Node(ProfessionalImage, ScenarioNavigationKind.Scenario, "creation_images", "ProfessionalImage.Title", "ProfessionalImage.Description", "create",
            tags: [ProfessionalImage, "professional_image_edit", "professional_image_locks", "professional_image_variants", "professional_image_models",
                "professional_image_selection", "professional_image_canvas_mouse", "professional_image_expand",
                "professional_image_objects", "professional_image_tasks", "professional_image_layers", "professional_image_tools", "professional_image_palette", "professional_image_text", "professional_realism"],
            related: [ImageGeneration, VisualScenario]),
        Node(VisualScenario, ScenarioNavigationKind.Scenario, "creation_images", "Visual.Title", "Visual.Description", "create",
            tags: ["visual_scenario", "visual_scenario_references", "visual_sensenova_solo", "visual_realism", "generation_model_remove"], related: [ImageGeneration]),
        Node(AnimatedAssets, ScenarioNavigationKind.Scenario, "creation_images", "Animation.Title", "Animation.Description", "smile",
            tags: ["animated_assets", "animation_quick", "animation_story", "animation_pack", "animation_auto_pack", "animation_realism"], related: [VisualScenario]),
        Node(VectorGeneration, ScenarioNavigationKind.Scenario, "creation_images", "Vector.Title", "Vector.Description", "create", tags: ["vector_graphics", "svg_generation"], related: [ImageGeneration]),
        Node(VectorEditor, ScenarioNavigationKind.Scenario, "utilities_images", "Vector.Editor.Title", "Vector.Editor.Description", "tools", tags: ["svg_viewer", "svg_editor", "svg_project", "svg_plasticity"], related: [VectorGeneration]),
        Node("analysis_images", ScenarioNavigationKind.Group, Analysis, "Navigation.Images", "", "analyze"),
        Node("experiment_tests", ScenarioNavigationKind.Group, Experiments, "Navigation.Tests", "", "experiment"),
        Node("experiment_finance", ScenarioNavigationKind.Group, Experiments, "Finance.Group", "", "finance"),
        Node("experiment_chats", ScenarioNavigationKind.Group, Experiments, "Navigation.Chats", "", "experiment"),
        Node("experiment_games", ScenarioNavigationKind.Group, Experiments, "Arcade.Group", "", "gamepad"),
        Node(LivingArcade, ScenarioNavigationKind.Scenario, "experiment_games", "Arcade.Title", "Arcade.Description", "gamepad",
            tags: ["living_arcade", "living_arcade_levels", "living_arcade_saves", "living_arcade_audio", "living_arcade_art", "living_arcade_scenery", "living_arcade_mechanics", "living_arcade_perspective", "living_arcade_gamedojo"]),
        Node(LetItOut, ScenarioNavigationKind.Scenario, "experiment_chats", "LetItOut.Title", "LetItOut.Description", "experiment",
            tags: ["let_it_out", "let_it_out_memory", "let_it_out_tree", "let_it_out_speech", "let_it_out_attachments", "let_it_out_audio", "let_it_out_recall", "let_it_out_export"]),
        Node(Finance, ScenarioNavigationKind.Scenario, "experiment_finance", "Finance.Title", "Finance.Description", "finance",
            tags: ["finance", "budget", "expenses", "income", "external_coverage", "financial_behavior", "savings_discussion"], related: []),
        Node(Literary, ScenarioNavigationKind.Scenario, "creation_literature", "Literary.Title", "Literary.Description", "create",
            tags: ["advisor", "writer", "retelling", "rag", "jelly", "export"], related: [Images]),
        Node(Images, ScenarioNavigationKind.Scenario, "analysis_images", "ImageAnalysis.Scenario.Title", "ImageAnalysis.Scenario.Description", "analyze",
            tags: ["image_description", "batch_description", "speech", "export"], related: [Literary]),
        Node(ImageLayers, ScenarioNavigationKind.Scenario, "analysis_images", "ImageLayers.Title", "ImageLayers.Description", "analyze",
            tags: ["image_layers", "image_layer_contours", "image_layer_history", "image_layer_text"], related: [Images]),
        Node(Sandbox, ScenarioNavigationKind.Scenario, "experiment_tests", "WorkStart.ReasoningTitle", "WorkStart.ReasoningDescription", "experiment",
            tags: ["research", "tools", "executor"], related: []),
        Node(NeuroConstructor, ScenarioNavigationKind.Scenario, "experiment_tests", "Neuro.Title", "Neuro.Description", "experiment",
            tags: ["neuro_constructor"])
    ]);

    public static ScenarioNavigationNode Get(string id) => Nodes.First(node => node.Id == id);

    // Mechanic labels and canonical entrances share this catalog; no per-page tag lists.
    public static IReadOnlyList<ScenarioNavigationTag> CloudTags { get; } = Array.AsReadOnly<ScenarioNavigationTag>(
    [
        new ScenarioNavigationTag("character_library", "Characters.Title", "Characters.Help", CharacterLibrary),
        new ScenarioNavigationTag("collage", "Collage.Title", "Collage.Description", Collage),
        new ScenarioNavigationTag("collage_character_card", "Collage.Card", "Collage.CardHelp", Collage),
        new ScenarioNavigationTag("image_layers", "ImageLayers.Title", "ImageLayers.Description", ImageLayers),
        new ScenarioNavigationTag("image_layer_contours", "ImageLayers.ContoursTag", "ImageLayers.ContoursTagHelp", ImageLayers),
        new ScenarioNavigationTag("image_layer_history", "ImageLayers.History", "ImageLayers.HistoryTagHelp", ImageLayers),
        new ScenarioNavigationTag("image_layer_text", "ImageLayers.TextTag", "ImageLayers.TextTagHelp", ImageLayers),
        new ScenarioNavigationTag("image_layer_lasso", "ImageLayers.Lasso", "ImageLayers.LassoHelp", ImageLayers),
        new ScenarioNavigationTag("image_layer_review", "ImageLayers.ReviewScene", "ImageLayers.ReviewSceneHelp", ImageLayers),
        new ScenarioNavigationTag("image_layer_background", "ImageLayers.CompleteFrame", "ImageLayers.CompleteFrameHelp", ImageLayers),
        new ScenarioNavigationTag("component_audit", "ComponentAudit.Title", "ComponentAudit.TagDescription", Utilities),
        Tag("local_storage", Utilities),
        new ScenarioNavigationTag("pc_inspector", "Inspector.Title", "Inspector.Help", Utilities),
        new ScenarioNavigationTag("stand_checks", "Stand.Title", "Stand.Help", Utilities),
        new ScenarioNavigationTag("voluntary_reports", "Reports.Title", "Reports.Help", Utilities),
        new ScenarioNavigationTag("header_resources", "Resources.Title", "Resources.Interaction", Utilities),
        new ScenarioNavigationTag("island_model_tasks", "Island.ModelTasks", "Island.ModelTasksDescription", Island),
        new ScenarioNavigationTag("island_core_chat", "Island.CoreChat", "Island.CoreChatDescription", Island),
        new ScenarioNavigationTag("island_player_voice", "Island.VoiceCommands", "Island.VoiceDescription", Island),
        new ScenarioNavigationTag("onec_assistance", "OneC.Title", "OneC.Description", OneC),
        new ScenarioNavigationTag("onec_projects", "OneC.Projects", "OneC.ProjectsDescription", OneC),
        new ScenarioNavigationTag("onec_checks", "OneC.CheckFile", "OneC.CheckerPreparationHint", OneC),
        new ScenarioNavigationTag(ThrowingGames, "ThrowingGames.Start.Title", "ThrowingGames.Start.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesWorldSetup, "ThrowingGames.World.Title", "ThrowingGames.World.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesWorldExpansion, "ThrowingGames.Layout.Title", "ThrowingGames.Layout.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesPerspective, "ThrowingGames.Perspective.Title", "ThrowingGames.Perspective.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesRefine, "ThrowingGames.World.RefineWithAi", "ThrowingGames.Refine.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesTerrain, "ThrowingGames.Terrain.Title", "ThrowingGames.Terrain.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesCollision, "ThrowingGames.Collision.Title", "ThrowingGames.Collision.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesSidePlaneSuggestion, "ThrowingGames.SideCollision.Suggest", "ThrowingGames.SideCollision.SuggestionDescription", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesSideAssembly, "ThrowingGames.SideAssembly.Title", "ThrowingGames.SideAssembly.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesSideRepair, "ThrowingGames.SideAssembly.Repair", "ThrowingGames.SideAssembly.RepairDescription", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesSidePlacement, "ThrowingGames.SideAssembly.Placement", "ThrowingGames.SideAssembly.PlacementDescription", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesSideFloorEdges, "ThrowingGames.SideAssembly.FloorEdges", "ThrowingGames.SideAssembly.FloorEdgesHint", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesObjectZones, "ThrowingGames.ObjectZones.Title", "ThrowingGames.ObjectZones.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesProjectile, "ThrowingGames.Projectile.Title", "ThrowingGames.Projectile.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesLauncher, "ThrowingGames.Launcher.Title", "ThrowingGames.Launcher.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesCannon, "ThrowingGames.Cannon.Title", "ThrowingGames.Cannon.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesRoundTarget, "ThrowingGames.RoundTarget.Title", "ThrowingGames.RoundTarget.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesParts, "ThrowingGames.Parts.Title", "ThrowingGames.Parts.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesIntegratedStand, "ThrowingGames.IntegratedStand.Title", "ThrowingGames.IntegratedStand.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesCamera, "ThrowingGames.Camera.Title", "ThrowingGames.Camera.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesAudio, "ThrowingGames.ProjectHub.Audio", "ThrowingGames.ProjectHub.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesStartScreen, "ThrowingGames.StartScreen.Title", "ThrowingGames.StartScreen.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesExport, "ThrowingGames.Export.Title", "ThrowingGames.Export.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesPlay, "ThrowingGames.ProjectHub.Game", "ThrowingGames.Game.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesExample, "ThrowingGames.Start.OpenExample", "ThrowingGames.Start.ExampleDescription", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesCalibration, "ThrowingGames.Calibration.Title", "ThrowingGames.Calibration.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesCalibrationGravity, "ThrowingGames.Calibration.GravityTab", "ThrowingGames.Calibration.GravityDescription", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesCalibrationShot, "ThrowingGames.Calibration.Shot.Toggle", "ThrowingGames.Calibration.Shot.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesDirectedShot, "ThrowingGames.Calibration.DirectedShot.Toggle", "ThrowingGames.Calibration.DirectedShot.Description", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesTargetShot, "ThrowingGames.Calibration.DirectedShot.TargetTitle", "ThrowingGames.Calibration.DirectedShot.TargetDescription", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesExpansionWishes, "ThrowingGames.Layout.ExpansionWishes", "ThrowingGames.Layout.ExpansionWishesDescription", ThrowingGames),
        new ScenarioNavigationTag(ThrowingGamesLayoutHistory, "ThrowingGames.Layout.History", "ThrowingGames.Layout.HistoryDescription", ThrowingGames),
        new ScenarioNavigationTag("visual_constructor", "VisualConstructor.Title", "VisualConstructor.Description", VisualConstructor),
        new ScenarioNavigationTag("wpf_project", "VisualConstructor.ProjectTag", "VisualConstructor.ProjectTagDescription", VisualConstructor),
        new ScenarioNavigationTag("build_exe", "VisualConstructor.ExportTag", "VisualConstructor.ExportTagDescription", VisualConstructor),
        new ScenarioNavigationTag("constructor_forms", "VisualConstructor.FormTag", "VisualConstructor.FormTagDescription", VisualConstructor),
        new ScenarioNavigationTag("constructor_transitions", "VisualConstructor.TransitionTag", "VisualConstructor.TransitionTagDescription", VisualConstructor),
        new ScenarioNavigationTag("constructor_actions", "VisualConstructor.ActionsTag", "VisualConstructor.ActionsTagDescription", VisualConstructor),
        new ScenarioNavigationTag("constructor_gemma", "VisualConstructor.GemmaTag", "VisualConstructor.GemmaTagDescription", VisualConstructor),
        new ScenarioNavigationTag("constructor_research", "VisualConstructor.Researcher", "VisualConstructor.ResearcherTagDescription", VisualConstructor),
        new ScenarioNavigationTag("constructor_preview_scale", "VisualConstructor.PreviewTag", "VisualConstructor.PreviewTagDescription", VisualConstructor),
        new ScenarioNavigationTag("game_sounds", "GameSounds.Title", "GameSounds.Description", GameSounds),
        new ScenarioNavigationTag("game_sound_layers", "GameSounds.Orchestration", "GameSounds.LayersDescription", GameSounds),
        new ScenarioNavigationTag("game_sound_projects", "GameSounds.Projects", "GameSounds.ProjectsDescription", GameSounds),
        new ScenarioNavigationTag("game_sound_export", "GameSounds.SaveAudio", "GameSounds.ExportDescription", GameSounds),
        new ScenarioNavigationTag("speech_assets", "SpeechAssets.Title", "SpeechAssets.Description", SpeechAssets),
        new ScenarioNavigationTag(SoundWorkshop, "SoundWorkshop.Title", "SoundWorkshop.Description", SoundWorkshop),
        new ScenarioNavigationTag("workshop_notes", "SoundWorkshop.NotesTag", "SoundWorkshop.DetectHelp", SoundWorkshop),
        new ScenarioNavigationTag("workshop_character", "SoundWorkshop.ColorTag", "SoundWorkshop.ColorHelp", SoundWorkshop),
        new ScenarioNavigationTag("workshop_rhythm", "SoundWorkshop.RhythmTag", "SoundWorkshop.RhythmHelp", SoundWorkshop),
        new ScenarioNavigationTag("workshop_repair", "SoundWorkshop.RepairTag", "SoundWorkshop.RepairHelp", SoundWorkshop),
        new ScenarioNavigationTag("workshop_mix", "SoundWorkshop.MixTag", "SoundWorkshop.MixHelp", SoundWorkshop),
        new ScenarioNavigationTag("living_arcade", "Arcade.Title", "Arcade.Description", LivingArcade),
        new ScenarioNavigationTag("external_agents", "ExternalAgents.Title", "ExternalAgents.Description", ExternalAgents),
        new ScenarioNavigationTag("codex_plugin_update", "ExternalAgents.UpdateTitle", "ExternalAgents.UpdateHelp", ExternalAgents),
        new ScenarioNavigationTag("external_agent_activity", "ExternalAgents.Activity.Title", "ExternalAgents.Activity.Help", ExternalAgents),
        new ScenarioNavigationTag("living_arcade_levels", "Arcade.Tag.Levels", "Arcade.Tag.LevelsHelp", LivingArcade),
        new ScenarioNavigationTag("living_arcade_saves", "Arcade.Tag.Saves", "Arcade.Tag.SavesHelp", LivingArcade),
        new ScenarioNavigationTag("living_arcade_audio", "Arcade.Tag.Audio", "Arcade.Tag.AudioHelp", LivingArcade),
        new ScenarioNavigationTag("living_arcade_art", "Arcade.Tag.Art", "Arcade.Tag.ArtHelp", LivingArcade),
        new ScenarioNavigationTag("living_arcade_scenery", "Arcade.Tag.Scenery", "Arcade.Tag.SceneryHelp", LivingArcade),
        new ScenarioNavigationTag("living_arcade_perspective", "Arcade.Tag.Perspective", "Arcade.PerspectiveHelp", LivingArcade),
        new ScenarioNavigationTag("living_arcade_mechanics", "Arcade.Tag.Mechanics", "Arcade.Tag.MechanicsHelp", LivingArcade),
        new ScenarioNavigationTag("living_arcade_gamedojo", "Arcade.Tag.GameDojo", "Arcade.Tag.GameDojoHelp", LivingArcade),
        new ScenarioNavigationTag("voice_input","Dictation.Title","Dictation.Help",Dictation),
        Tag("engine_sets", Creation),
        Tag("office_reader", OfficeReader),
        new ScenarioNavigationTag("office_editor", "OfficeEditor.Entry", "OfficeEditor.Description", OfficeEditor),
        new ScenarioNavigationTag("office_editor_capture", "OfficeEditor.Capture", "OfficeEditor.CaptureTip", OfficeEditor),
        new ScenarioNavigationTag("office_editor_project", "OfficeEditor.Project", "OfficeEditor.ProjectDescription", OfficeEditor),
        new ScenarioNavigationTag("office_project_sheets", "OfficeEditor.ProjectSheets", "OfficeEditor.SheetsDescription", OfficeEditor),
        new ScenarioNavigationTag("office_project_journals", "OfficeEditor.ProjectJournals", "OfficeEditor.JournalsDescription", OfficeEditor),
        new ScenarioNavigationTag("office_workbook_formulas", "OfficeEditor.WorkbookFormulas", "OfficeEditor.WorkbookFormulasDescription", OfficeEditor),
        new ScenarioNavigationTag("office_book_editing", "OfficeEditor.NativeBooks", "OfficeEditor.NativeBooksDescription", OfficeEditor),
        new ScenarioNavigationTag("office_slide_editing", "OfficeEditor.NativeSlidesTitle", "OfficeEditor.NativeSlidesDescription", OfficeEditor),
        new ScenarioNavigationTag("office_paragraph_translation","OfficeEditor.ReviewTitle","OfficeEditor.ReviewTranslationHint",OfficeEditor),
        new ScenarioNavigationTag("office_special_characters", "OfficeSymbols.Title", "OfficeSymbols.Description", OfficeEditor),
        new ScenarioNavigationTag("office_symbol_suggestions", "OfficeSymbols.SuggestionsTitle", "OfficeSymbols.SuggestionsDescription", OfficeEditor),
        new ScenarioNavigationTag("office_editor_web_search", "OfficeRephrase.Search", "OfficeRephrase.SearchDescription", OfficeEditor),
        new ScenarioNavigationTag("office_selection_actions", "OfficeRephrase.Title", "OfficeRephrase.Description", OfficeEditor),
        new ScenarioNavigationTag("office_document_summary", "OfficeSummary.Title", "OfficeSummary.Description", OfficeEditor),
        Tag("office_reader_ai", OfficeReader),
        Tag("office_reader_speech", OfficeReader),
        Tag("office_reader_translation", OfficeReader),
        Tag("text_to_book", BookConversion), Tag("book_merge", BookConversion), Tag("book_shell", BookConversion),
        Tag("book_view", BookConversion), Tag("book_editor", BookConversion), Tag("book_smart", BookConversion), Tag("book_logs", BookConversion),
        new(VideoRepair, "VideoRepair.Title", "VideoRepair.Description", VideoRepair),
        new("video_repair_track", "VideoRepair.Track", "VideoRepair.TrackHelp", VideoRepair),
        new("video_repair_variants", "VideoRepair.Variants", "VideoRepair.CompareHelp", VideoRepair),
        new("video_repair_layers", "VideoRepair.Layers", "VideoRepair.LayersHelp", VideoRepair),
        new("video_repair_surface", "VideoRepair.Surface", "VideoRepair.SurfaceHelp", VideoRepair),
        new("song_clip_direction", "SongClip.Direction.Name", "SongClip.Direction.Hint", SongClip),
        new("song_clip_cast", "SongClip.Direction.CastTitle", "SongClip.Direction.CastHint", SongClip),
        new("song_clip_library", "SongClip.Library.Title", "SongClip.Library.Hint", SongClip),
        Tag("song_clip", SongClip), Tag("pi_h3_dwd", SongClip), Tag("shorts", Shorts),
        new("song_clip_deno", "VideoUpscale.Mode.Deno", "SongClip.PickerDeno", SongClip),
        new("song_clip_ultra", "SongClip.Ultra.Title", "SongClip.Ultra.Tag", SongClip),
        new("song_clip_ultra_time", "SongClip.Ultra.TimingTag", "SongClip.Ultra.TimingDescription", SongClip),
        new("song_clip_deno_turbo", "SongClip.DenoTurbo", "SongClip.DenoTurboHint", SongClip),
        new("song_clip_lip_sync", "SongClip.LipSyncToggle", "SongClip.LipSyncHint", SongClip),
        new("shorts_screenwriter", "Shorts.ScriptTitle", "Shorts.ScriptDescription", Shorts),
        new("shorts_roulette", "Shorts.DiceTitle", "Shorts.DiceDescription", Shorts),
        new("shorts_song_lip_sync", "Shorts.LipSyncTitle", "Shorts.LipSyncHint", Shorts),
        new("song_clip_intro", "SongClip.Intro.Toggle", "SongClip.Intro.Description", SongClip),
        new("song_clip_age18", "SongClip.Credits.AgeTitle", "SongClip.Credits.AgeInfo", SongClip),
        new("song_clip_credits", "SongClip.Credits.Title", "SongClip.Credits.Info", SongClip),
        new("song_clip_scene_turbo", "SongClip.DenoTurboSituational", "SongClip.DenoTurboSituationalHint", SongClip),
        new("song_clip_screenwriter", "SongClip.Screenwriter.Title", "SongClip.Screenwriter.Description", SongClip),
        new("song_clip_screenwriter_markdown", "SongClip.Screenwriter.MarkdownExport", "SongClip.Screenwriter.MarkdownDescription", SongClip),
        new("song_clip_scene_timing", "SongClip.Screenwriter.TimingTitle", "SongClip.Screenwriter.TimingDescription", SongClip),
        new("song_clip_scene_merge", "SongClip.Screenwriter.MergeTitle", "SongClip.Screenwriter.MergeDescription", SongClip),
        new("song_clip_scene_references", "SongClip.Screenwriter.ReferencesTitle", "SongClip.Screenwriter.ReferencesDescription", SongClip),
        new("song_clip_live_preview", "SongClip.LivePreviewTitle", "SongClip.LivePreviewDescription", SongClip),
        new("song_clip_frame_history", "SongClip.HistoryTitle", "SongClip.HistoryDescription", SongClip),
        new("song_clip_lightpro", "LightPro.Title", "LightPro.Description", SongClip),
        new("song_clip_lightpro_layers", "SongClip.Light.Materials.Layers", "SongClip.Light.Materials.LayersHint", SongClip),
        new("song_clip_lightpro_review", "LightPro.Director.Recheck", "LightPro.Director.RecheckHint", SongClip),
        new("song_clip_lightpro_solo", "SongClip.Light.Materials.Solo", "SongClip.Light.Materials.SoloDescription", SongClip),
        new("song_clip_inspection", "LightPro.Inspection", "LightPro.InspectionHint", SongClip),
        new("song_clip_timing_highlight", "SongClip.TimingTitle", "SongClip.TimingDescription", SongClip),
        new("song_clip_generation_settings", "SongClip.GenerationSettings", "SongClip.GenerationSettings.Description", SongClip),
        new("shorts_deno", "Shorts.DenoVariant", "SongClip.DenoAccelerateHint", Shorts),
        new("shorts_deno_turbo", "SongClip.DenoTurbo", "VideoPrep.H3DenoTurboHint", Shorts),
        new("shorts_live_preview", "Shorts.LivePreviewTitle", "Shorts.LivePreviewDescription", Shorts),
        new("video_external_song", "ExternalSong.TagTitle", "ExternalSong.TagDescription", SongClip),
        new("video_reference_descriptions", "VideoRefCheck.Title", "VideoRefCheck.Explanation", VideoGeneration),
        new("video_generation_auto_continue", "VideoGeneration.AutoContinueTitle", "VideoGeneration.AutoContinueDescription", VideoGeneration),
        new("song_clip_kandinsky_export", "SongClip.KandinskyExport", "SongClip.KandinskyExportHint", SongClip),
        new("video_failure_report", "VideoGeneration.FailureReportTitle", "VideoGeneration.FailureReportDescription", VideoGeneration),
        new("video_generation_deno", "VideoUpscale.Mode.Deno", "VideoPrep.H3DenoSizeHint", VideoGeneration),
        new("video_generation_deno_turbo", "VideoPrep.H3DenoTurbo", "VideoPrep.H3DenoTurboHint", VideoGeneration),
        Tag("video_upscale", VideoUpscale), Tag("video_upscale_preview", VideoUpscale), Tag("video_upscale_chain", VideoUpscale),
        Tag("video_upscale_deno", VideoUpscale),
        new("video_upscale_kandinsky", "VideoUpscale.Mode.Kandinsky", "VideoUpscale.Mode.Kandinsky.Help", VideoUpscale),
        new("deno_quality", "DenoQuality.Title", "DenoQuality.Hint", SongClip),
        new("deno_motion", "DenoQuality.Motion", "DenoQuality.MotionHint", SongClip),
        new("deno_dense_finish", "DenoQuality.DenseFinish", "DenoQuality.DenseFinishHint", SongClip),
        new("deno_light_detail", "DenoQuality.LightDetail", "DenoQuality.LightDetailHint", SongClip),
        new("deno_background", "DenoQuality.Background", "DenoQuality.BackgroundHint", SongClip),
        Tag("video_converter", VideoConverter), Tag("video_compression", VideoConverter), Tag("video_resolution", VideoConverter),
        Tag("material_links", MaterialLinks), Tag("material_links_audio", MaterialLinks), Tag("material_links_subtitles", MaterialLinks),
        Tag("let_it_out", LetItOut),
        Tag("let_it_out_memory", LetItOut),
        Tag("let_it_out_tree", LetItOut),
        Tag("let_it_out_speech", LetItOut),
        Tag("let_it_out_attachments", LetItOut),
        Tag("let_it_out_audio", LetItOut),
        Tag("let_it_out_recall", LetItOut),
        Tag("let_it_out_export", LetItOut),
        Tag("lyric_video", LyricVideo), Tag("matrix_rain", LyricVideo), Tag("video_rain_text", LyricVideo),
        Tag("photo_narrator", PhotoNarrator),
        Tag("video_editor", VideoEditor), Tag("video_narration", VideoEditor), Tag("video_subtitles", VideoEditor), Tag("video_svg", VideoEditor),
        Tag("video_linked_selection", VideoEditor), Tag("video_audio_stretch", VideoEditor), Tag("video_waveform", VideoEditor),
        Tag("video_project_archive", VideoEditor), Tag("video_expanded_preview", VideoEditor),
        Tag("video_background_music", VideoEditor), Tag("video_narrator_models", VideoEditor),
        Tag("video_timeline_tools", VideoEditor), Tag("video_overlays", VideoEditor), Tag("video_effekseer", VideoEditor),
        Tag("video_gl_transitions", VideoEditor), Tag("video_motion_smoothing", VideoEditor), Tag("video_wan_alpha", VideoEditor),
        Tag("video_generation", VideoGeneration), Tag("video_concept", VideoGeneration), Tag("video_concept_ai", VideoGeneration), Tag("video_development", VideoGeneration), Tag("video_world", VideoGeneration), Tag("video_assistant_warmup", VideoGeneration), Tag("video_reference_prompts", VideoGeneration),
        Tag("video_storyboard", VideoGeneration), Tag("video_preparation_export", VideoGeneration), Tag("video_generator_plan", VideoGeneration), Tag("video_h3_preparation", VideoGeneration),
        Tag("music_preparation", Music), Tag("music_ace_ideas", Music), Tag("music_ace_retake", Music), Tag("music_score_plans", Music), Tag("music_score_editor", Music), Tag("music_score_sections", Music), Tag("music_midi", Music), Tag("music_melody", Music),
        Tag("music_poetry", Music), Tag("music_poetry_sessions", Music), Tag("music_poetry_assembly", Music),
        Tag("music_generation", Music), Tag("music_resing", Music), Tag("music_duration", Music), Tag("music_poetry_reasoning", Music), Tag("music_lyrics_sync", Music), Tag("music_poetry_search", Music),
        Tag("music_formats", Music), Tag("music_metadata", Music), Tag("music_stems", Music), Tag("music_audio_cover", Music), Tag("music_audio_references", Music), Tag("music_audio_processing", Music), Tag("music_cover", Music), Tag("music_projects", Music), Tag("music_history", Music), Tag("music_examples", Music),
        Tag("music_expert", Music), Tag("music_presets", Music), Tag("music_models", Music), Tag("music_tuning", Music),
        Tag("music_flash", Music), Tag("music_hybrid", Music), Tag("music_flash_preview", Music), Tag("music_flash_sound", Music), Tag("music_model_switch", Music), Tag("music_model_remove", Music), Tag("music_bf16", Music), Tag("music_studio", Music), Tag("music_diffrhythm", Music), Tag("music_heartmula", Music),
        Tag("music_wishes", Music), Tag("music_performers", Music), Tag("music_text_tools", Music), Tag("music_rhyme", Music), Tag("music_rhyme_creative", Music), Tag("music_player", Music), Tag("music_status", Music), Tag("music_lyrics_library", Music), Tag("music_lora", Music),
        new ScenarioNavigationTag(MusicLoraTraining, "Music.Training.Title", "Music.Training.Description", MusicLoraTraining),
        Tag("advisor", Literary), Tag("writer", Literary), Tag("retelling", Literary),
        Tag("rag", Literary), Tag("jelly", Literary), Tag("anchors", Literary),
        Tag("route", Literary), Tag("idea", Literary), Tag("import", Literary),
        Tag("export", Literary), Tag("calibration", Literary),
        Tag("image_description", Images), Tag("batch_description", Images), Tag("speech", Images),
        Tag("research", Sandbox), Tag("tools", Sandbox), Tag("executor", Sandbox),
        new ScenarioNavigationTag("neuro_constructor", "Neuro.Title", "Neuro.Description", NeuroConstructor),
        new ScenarioNavigationTag("neuro_auto_build", "Neuro.AutoTag", "Neuro.AutoTagDescription", NeuroConstructor),
        Tag("literature", "creation_literature"), Tag("images", "analysis_images"),
        Tag("experiments", Experiments), Tag("finance", Finance), Tag("budget", Finance),
        Tag("expenses", Finance), Tag("income", Finance), Tag("external_coverage", Finance), Tag("financial_behavior", Finance), Tag("savings_discussion", Finance),
        Tag("screenshot", Capture), Tag("screen_capture", Capture), Tag("gif_capture", Capture), Tag("video_capture", Capture),
        Tag("vector_graphics", VectorGeneration), Tag("svg_generation", VectorGeneration),
        Tag("svg_viewer", VectorEditor), Tag("svg_editor", VectorEditor), Tag("svg_project", VectorEditor), Tag("svg_plasticity", VectorEditor),
        Tag("image_generation", ImageGeneration), Tag("image_variation", ImageGeneration), Tag("minimax_h3_image", ImageGeneration), Tag("image_generation_warmup", ImageGeneration), Tag("ideogram46", ImageGeneration),
        new ScenarioNavigationTag(ProfessionalImage, "ProfessionalImage.Title", "ProfessionalImage.Description", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_edit", "ProfessionalImage.EditTag", "ProfessionalImage.EditTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_locks", "ProfessionalImage.LocksTag", "ProfessionalImage.LocksTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_variants", "ProfessionalImage.VariantsTag", "ProfessionalImage.VariantsTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_models", "ProfessionalImage.ModelsTag", "ProfessionalImage.ModelsTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_selection", "ProfessionalImage.ObjectSelectionTag", "ProfessionalImage.ObjectSelectionTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_canvas_mouse", "ProfessionalImage.CanvasMouseTag", "ProfessionalImage.CanvasMouseTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_expand", "ProfessionalImage.ExpandCanvasTag", "ProfessionalImage.ExpandCanvasTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_tasks", "ProfessionalImage.TaskTag", "ProfessionalImage.TaskTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_objects", "ProfessionalImage.ObjectLibrary", "ProfessionalImage.ObjectLibraryTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_layers", "ProfessionalImage.Layers", "ProfessionalImage.LayersTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_tools", "ProfessionalImage.ToolsTag", "ProfessionalImage.ToolsTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_palette", "ProfessionalImage.PaletteTag", "ProfessionalImage.PaletteTagDescription", ProfessionalImage),
        new ScenarioNavigationTag("professional_image_text", "ProfessionalImage.TextTool", "ProfessionalImage.TextTagDescription", ProfessionalImage),
        Tag("character_cards_2d", CharacterCards), Tag("character_wardrobe", CharacterCards),
        Tag(Character3D, Character3D), Tag("character_3d_views", Character3D), Tag("character_3d_variants", Character3D),
        Tag("character_3d_pose", Character3D), Tag("character_3d_render", Character3D), Tag("character_3d_wardrobe", Character3D),
        Tag("character_3d_shape", Character3D), Tag("character_3d_sculpt", Character3D),
        Tag("visual_scenario", VisualScenario), Tag("visual_scenario_references", VisualScenario),
        Tag("visual_sensenova_solo", VisualScenario),
        Tag("visual_realism", VisualScenario), Tag("professional_realism", ProfessionalImage),
        Tag("throwing_realism", ThrowingGames), Tag("animation_realism", AnimatedAssets),
        Tag("video_reference_realism", VideoGeneration),
        new("image_redraw_realism", "ImageUtility.Method.ideogram46-realism.Name", "ImageUtility.Method.ideogram46-realism.Description", ImageUtility),
        new ScenarioNavigationTag("animated_assets", "Animation.Title", "Animation.Description", AnimatedAssets),
        new ScenarioNavigationTag("animation_quick", "Animation.Quick", "Animation.QuickHelp", AnimatedAssets),
        new ScenarioNavigationTag("animation_story", "Animation.Scene", "Animation.SceneHelp", AnimatedAssets),
        new ScenarioNavigationTag("animation_pack", "Animation.Pack", "Animation.PackHelp", AnimatedAssets),
        new ScenarioNavigationTag("animation_auto_pack", "Animation.AutoPackCreate", "Animation.AutoPackHelp", AnimatedAssets),
        Tag("generation_model_remove", ImageGeneration),
        Tag("generation_history", ImageGeneration), Tag("image_autosave", ImageGeneration), Tag("generation_model_switch", ImageGeneration), Tag("prompt_spelling", ImageGeneration), Tag("prompt_assistant", ImageGeneration), Tag("image_reference", ImageGeneration), Tag("image_metadata", ImageGeneration), Tag("image_resize", "utilities_images"),
        Tag("image_upscale", ImageUtility), Tag("image_convert", ImageUtility), Tag("image_batch", ImageUtility), Tag("image_shell", ImageUtility),
        new("image_upscale_kandinsky", "ImageUtility.Method.kandinsky-imagesr-2.Name", "ImageUtility.Method.kandinsky-imagesr-2.Description", ImageUtility),
        Tag("github_releases", Publisher), Tag("vk_publishing", Publisher), Tag("publishing_queue", Publisher),
        Tag("audio_convert", Utilities), Tag("audio_shell", Utilities), Tag("rag_books", RagBooks), Tag("rag_lexicon", RagBooks), Tag("stress_tables", RagBooks), Tag("file_metadata", Metadata), Tag("background_pause", Utilities), Tag("emergency_stop", Utilities), Tag("voice_notifications", Utilities),
        Tag("character_knowledge", CharacterKnowledge), Tag("character_behavior_rules", CharacterKnowledge),
        new("scenario_favorites", "Navigation.Favorites", "Cloud.Description.scenario_favorites", Utilities)
    ]);

    public static ScenarioNavigationTag GetTag(string id) => CloudTags.First(tag => tag.Id == id);

    private static ScenarioNavigationTag Tag(string id, string target) =>
        new(id, "Cloud.Tag." + id, "Cloud.Description." + id, target);

    public static IEnumerable<ScenarioNavigationNode> Children(string? parentId) =>
        Nodes.Where(node => node.ParentId == parentId);

    public static IEnumerable<ScenarioNavigationNode> ScenarioCards(string groupId) =>
        Children(groupId).Where(node => node.Id is not (OfficeReader or Dictation or ExternalAgents));

    private static ScenarioNavigationNode Node(string id, ScenarioNavigationKind kind, string? parent,
        string title, string hint, string icon, bool available = true, string[]? tags = null, string[]? related = null, bool placeholder = false) =>
        new(id, kind, parent, title, hint, icon, available, id,
            Array.AsReadOnly(tags ?? []), Array.AsReadOnly(related ?? []), placeholder);
}
