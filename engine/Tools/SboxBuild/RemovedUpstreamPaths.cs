using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Facepunch;

// Upstream keeps editing these, so replaying our deletion onto a newer upstream stops on a modify/delete conflict for each file it touched. Self-contained: Sandbox.Test.Unit compiles it in.
internal static class RemovedUpstreamPaths
{
	public static readonly string[] Paths =
	[
		"game/addons/citizen",
		"game/addons/content",
		"game/addons/sandbox",
		"game/addons/flatgrass",
		// Upstream's benchmark scenes, built on the citizen and content addons' art and on Facepunch cloud packages
		"game/addons/benchmark",
		"game/templates/sandbox.addon",
		// A test of the sandbox addon's duplicator, which it compiles in
		"engine/Tests/Sandbox.Test.Unit/DupeSelectionTests.cs",
		// Launched Facepunch's own s&box editor through its Steam app; f&rtbox has no Steam app for it to install.
		"engine/Tools/EditorLauncher",
		// An old launcher entry point no project compiles; it persisted the user-level FACEPUNCH_ENGINE.
		"engine/Launcher/Launcher.cs",
		// The s&box platform menu (start screen, game browser, lobbies, pause menu, overlays), built on Facepunch's online
		// services and art. f&rtbox has no platform UI: the client shows only its game, as an exported game does. Its
		// developer console and the overlays a game draws on stay (Kept).
		"game/addons/menu",
		// Borealis.Source2's readers of Valve's compiled formats, each a file that is only a reader or that only the readers
		// used. The rest of the folder is upstream's, less the members that read (marked f&rtbox in each file).
		// A compiled resource's block table, binary KV3 (its data block), NTRO introspection, VPK packages and the cursor they parse with
		"engine/Borealis.Source2/Resources",
		// Decoders of the compression inside compiled files: Zstandard and LZ4 blocks, meshoptimizer's vertex and index streams
		"engine/Borealis.Source2/Compression/Zstd.cs",
		"engine/Borealis.Source2/Compression/Lz4.cs",
		"engine/Borealis.Source2/Compression/Meshopt.cs",
		// The PNG a compiled texture can hold in place of mips; a source image is decoded by our importer
		"engine/Borealis.Source2/Compression/Png.cs",
		// Valve's Zstandard dictionary for compiled shaders, from Valve's source
		"engine/Borealis.Source2/Compression/VfxDictionary.zdict",
		// A compiled texture's header and its sheet block
		"engine/Borealis.Source2/Materials/TextureHeader.cs",
		"engine/Borealis.Source2/Materials/TextureSheetReader.cs",
		// A compiled shader (.shader_c): its programs, static combos, render state and bytecode
		"engine/Borealis.Source2/Shaders",
		// The evaluator of a compiled shader's render-state expressions (vfx's compiled-expression bytecode)
		"engine/Borealis.Shaders/ShaderExpression.cs",
		// A package of compiled content (a VPK's), which ContentFiles searched after its folders
		"engine/Borealis.Content/IContentPackage.cs",
		// A compiled model's mesh buffers and what importing one collects (physics, morphs, hitboxes, attachments)
		"engine/Borealis.Source2/Models/ModelFile.Import.cs",
		"engine/Borealis.Source2/Models/ModelFile.MeshBuffers.cs",
		// A compiled sound (.vsnd_c)
		"engine/Borealis.Source2/Sounds/SoundResource.cs",
		// A compiled map's entity lump (.vents_c)
		"engine/Borealis.Source2/World/EntityLump.cs",
		// Borealis's lab and sample, built on reading compiled packages and maps
		"engine/Launcher/BorealisLab",
		"engine/Launcher/BorealisVulkanSample",
		"engine/Launcher/LabShared",
		// The pinned corpus of published package shaders, fetched from Facepunch's CDN
		"engine/Tests/Borealis.Vulkan.Test/ModelFileTests.cs",
		"engine/Tests/ShaderCorpus",
		// Tests of Borealis.Source2's readers of compiled files
		"engine/Tests/Borealis.Vulkan.Test/WebStreamedTextureTests.cs",
		"engine/Tests/Borealis.Vulkan.Test/ZstdTests.cs",
		"engine/Tests/Borealis.Vulkan.Test/PngTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/Kv3VersionOneTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/ResourceReaderFuzzTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/SoundResourceTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/WorldVisibilityTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/TextureSheetTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/ModelFileGeometryTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/MeshoptTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/MapAggregateFragmentTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/Kv3SharedValueTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/Kv3VersionFiveTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/Kv3VersionFourTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/Kv3VersionZeroTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/ModelMemoryTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/TextureFileMemoryTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/WorldResourceTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/CompiledMaterialTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/MountedSoundTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Mounting/CompiledModelMountTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/MountedAnimationTests.cs",
		// Paths and GUIDs of compiled resources the tests write and read back: this engine reads no compiled file
		"engine/Tests/Sandbox.Test.Integration/Resources/PathAuthorityTests.cs",
		// A dedicated server installing a game's cloud packages from Facepunch's backend: f&rtbox has no cloud packages
		"engine/Tests/Sandbox.Test.Integration/Network/ServerPackagesTests.cs",
		"engine/Tests/Sandbox.Test.Engine/Resources/CompiledResourceReaderTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/ProceduralMeshBufferTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Texture/TextureDescriptionTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/MaterialShaderNameTests.cs",
		"engine/Tests/Sandbox.Test.Engine/ContentBuild/ModuleMaterialLayoutTests.cs",
		"engine/Tests/Sandbox.Test.NetSim/MapVisibilityTests.cs",
		// Resident resources reloaded from compiled files linked in by package mounts, and compiled texture data streamed
		// from the platform's CDN: this engine reads no compiled file and has no cloud packages
		"engine/Tests/Sandbox.Test.Integration/Resources/SymlinkReloadTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/TextureWebStreamingTests.cs",
		// Skeletons, clips and graphs written as compiled resources and loaded back by GUID: this engine reads no compiled
		// file; graphs load from their .ag source, and Frtbox.Test.Animation checks the graph runtime on those
		"engine/Tests/Sandbox.Test.Integration/Resources/AnimationResourceGuidTests.cs",
		// A Steam game server started in the Integration suite, whose runs keep Steam off (FRTBOX_STEAM=0): Frtbox.Test.Steam's
		// game server peer checks the same initialisation, logon and connections where Steam runs
		"engine/Tests/Sandbox.Test.Integration/Engine/SteamServerTest.cs",
		// Steps that drive Borealis's lab or the published package shader corpus
		"engine/Tools/SboxBuild/Steps/BorealisRenderTests.cs",
		"engine/Tools/SboxBuild/Steps/RenderTestsPullRequest.cs",
		"engine/Tools/SboxBuild/Steps/ShaderCorpus.cs",
		// The editor's s&box platform features: the cloud package picker, publishing assets and projects to sbox.game,
		// the remote Library Manager, Workshop addons, cloud package references, organisations, Twitch streaming and
		// sbox.game package search for agents. f&rtbox's editor makes games; it has no platform to publish to or browse.
		"engine/Sandbox.Tools/ControlWidget/GamePackageControlWidget.cs",
		"engine/Sandbox.Tools/ControlWidget/PackageSelector.cs",
		"game/addons/tools/Code/Editor/BatchPublisher",
		"game/addons/tools/Code/Editor/ProjectSettings/AddonsCategory.cs",
		"game/addons/tools/Code/Editor/ProjectSettings/PackageReferences.cs",
		"game/addons/tools/Code/Editor/ProjectSettings/StreamerTitleButton.cs",
		"game/addons/tools/Code/Inspectors/AssetPublishMenu.cs",
		"game/addons/tools/Code/Inspectors/AssetPublishWidget.cs",
		"game/addons/tools/Code/LibraryManager",
		"game/addons/tools/Code/Mcp/Packages.cs",
		"game/addons/tools/Code/Widgets/ControlWidgets/OrganisationControlWidget.cs",
		"game/editor/Hammer/Code/HammerCloudBrowser.cs",
		// The map picker's Workshop map browser (GenericPicker made one for map pickers)
		"game/addons/tools/Code/Editor/WorkshopBrowser",
		// The publish wizard (upload to sbox.game and the Steam Workshop) and its Workshop item picker. The content selection it
		// shared with exports stays (Wizards/Publish/PublishSettingsWidget.cs and the widgets beside it, Project Settings >
		// Exported Content), as does PublishConfig, which the export wizard uses.
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.1.ReviewWizardPage.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.1a.WorkshopChoices.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.2a.Compile.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.2c.AssetReview.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.3.UploadWizardPage.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.4.FinalizeWizardPage.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.4a.WorkshopUploadPage.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.5.SuccessWizardPage.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.BaseWizardPage.cs",
		"game/addons/tools/Code/Editor/Wizards/Publish/PublishPage.CreatePublisher.cs",
		"game/addons/tools/Code/Editor/WorkshopPublisher",
		// The launcher's old Qt start window, which the panel launcher (PanelUI/LauncherWindow.cs) replaced and nothing creates:
		// it linked s&box's documentation and fetched facepunch.sandbox from the package backend. Widgets/ProjectTemplate.cs stays.
		"engine/Launcher/StandaloneTest/Widgets/HomeWidget.cs",
		"engine/Launcher/StandaloneTest/Widgets/ItemRow.cs",
		"engine/Launcher/StandaloneTest/Widgets/LaunchFlags.cs",
		"engine/Launcher/StandaloneTest/Widgets/LogoWidget.cs",
		"engine/Launcher/StandaloneTest/Widgets/ProjectCreator.cs",
		"engine/Launcher/StandaloneTest/Widgets/ProjectRow.cs",
		"engine/Launcher/StandaloneTest/Widgets/ProjectRow.ContextMenu.cs",
		"engine/Launcher/StandaloneTest/Widgets/ProjectTemplates.cs",
		"engine/Launcher/StandaloneTest/Widgets/SidebarButton.cs",
		"engine/Launcher/StandaloneTest/Widgets/SidebarWidget.cs",
		"engine/Launcher/StandaloneTest/Widgets/StartupWindow.cs",
		"engine/Launcher/StandaloneTest/Widgets/StartupWindow.Toggle.cs",
		// Tested the old menu's friends list
		"engine/Tests/Sandbox.Test.Unit/FriendPartyGroupingTests.cs",
		// Fetched unpinned prebuilt binaries from Facepunch/sbox-thirdparty into game/bin; our natives come from public sources
		"engine/Tools/SboxBuild/Steps/DownloadThirdParty.cs",
		// Valve's tool data that nothing here reads: Hammer, ModelDoc and other native tools' help text, VGUI schemes, Source
		// Filmmaker's animation groups, the Workshop addon FGDs, the native tool list, and the .meta files of Valve-style tool
		// images that aren't in the repo
		"game/core/resource",
		"game/core/cfg/sfm_default_animation_groups.vcfg",
		"game/core/tools/workshop_addoninfo.fgd",
		"game/core/tools/workshop_addoninfo_base.fgd",
		"game/bin/enginetools.txt",
		"game/core/tools/images/valve_style",
		"game/core/tools/images/common/valve_gear_med.png.meta",
		"game/core/tools/images/common/valve_gear_sm.png.meta",
		"game/core/tools/images/common/valve_small.png.meta",
		// Intel's CMAA2 DirectX 11 host code, kept beside the shaders as a reference and built by nothing
		"game/core/shaders/common/thirdparty/vaCMAA2DX11.cpp",
		// The asset browsers' and pickers' Mounts section, which browsed other installed games' content through the mount host:
		// f&rtbox doesn't read another game's content, and its mount host loads none (Sandbox.Mounting.Directory)
		"game/addons/tools/Code/Editor/AssetBrowser/Mounts",
		"game/addons/tools/Code/Editor/AssetBrowser/Locations/MountLocation.cs",
		"game/addons/tools/Code/Editor/AssetBrowser/Nodes/MountSourceNode.cs",
		// The mount API's readers of another game's compiled resources and VPKs, and the importer of a compiled model they build on
		"engine/Sandbox.Engine/Game/Mount/CompiledAnimation.cs",
		"engine/Sandbox.Engine/Game/Mount/CompiledMaterial.cs",
		"engine/Sandbox.Engine/Game/Mount/CompiledModel.cs",
		"engine/Sandbox.Engine/Game/Mount/CompiledResource.cs",
		"engine/Sandbox.Engine/Game/Mount/CompiledSound.cs",
		"engine/Sandbox.Engine/Game/Mount/CompiledTexture.cs",
		"engine/Sandbox.Engine/Game/Mount/VpkFile.cs",
		"engine/Sandbox.Engine/Resources/Model/VmdlImporter.cs",
		"engine/Sandbox.Engine/Resources/Model/VmdlImporter.Hitboxes.cs",
		"engine/Sandbox.Engine/Resources/Model/VmdlImporter.Morphs.cs",
		"engine/Sandbox.Engine/Resources/Model/VmdlImporter.Physics.cs",
		// A compiled texture's description and pixels; Frtbox/EngineTextureServices.Source.cs describes one from its source
		"engine/Sandbox.Engine/Resources/Textures/EngineTextureServices.Compiled.cs",
		// The editor's Asset Workshop: browsing, voting on and installing Steam Workshop asset packs, and its styles and the
		// Workshop publisher's. The asset pack library code in Sandbox.Tools stays, unregistered: nothing in this editor opens it.
		"game/addons/tools/Code/Editor/AssetWorkshop",
		"game/addons/editor/assets/styles/assetworkshop.scss",
		"game/addons/editor/assets/styles/workshoppublisher.scss",
		// Its asset pack installer and the Workshop publisher of asset packs; AssetPackContent stays for the project
		// publisher's Workshop content, which reads its local-path check
		"engine/Sandbox.Tools/Utility/AssetWorkshop",
		"engine/Sandbox.Tools/Utility/ProjectPublisher/AssetPackPublisher.cs",
		"engine/Tests/Sandbox.Test.Unit/Publishing/AssetPackInstallTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Publishing/AssetPackPublishingTests.cs",
		// Packed the legacy shader include set into engine2, which this engine never loads
		"engine/Tools/ShaderProc",
		"engine/Tools/SboxBuild/Steps/ShaderProc.cs",
		// Compiled package shader tooling: mounting a package's compiled shaders and the published shader corpus
		"engine/Borealis.Backend/PassModules.Mount.cs",
		"engine/Borealis.Backend/ShaderCorpus.cs",
		// A live cloud package's graphs, fetched from the package backend
		"engine/Tests/Sandbox.Test.Integration/ActionGraphs/LiveGamePackage.cs",
		// Uploaded build artifacts to Facepunch's storage
		"engine/Tools/SboxBuild/Steps/UploadBuildArtifacts.cs",
		// Art of unknown origin (a GIMP file of a ModelDoc preview)
		"game/core/tools/images/modeldoc_editor/preview_outliner_cloth.xcf",
		// Faked a native producer's owned result snapshots to check their release; the managed backend's slots return
		// natural types (arrays, strings), so no snapshot crosses and there is nothing to release
		"engine/Tests/Sandbox.Test.Engine/InteropSnapshotTests.cs",
		// Where Borealis.Source2 finds a compiled file, and bounds checks of compiled shaders' expressions: neither reader is in the tree
		"engine/Tests/Sandbox.Test.Unit/Borealis/ContentFilesOrderTests.cs",
		"engine/Tests/Sandbox.Test.Unit/Borealis/ShaderExpressionBoundsTests.cs",
		// The sbox.game backend's HTTP response cache, which the inert backend services have no use for
		"engine/Tests/Sandbox.Test.Unit/Services/BackendResponseEncodingTest.cs",
		// Native's checks of compiled files it reads (models, physics, animation, binary KeyValues3), a compiled model's mesh
		// counts, and a compiled shader replacing another as a mount changes: this engine reads no compiled file
		"engine/Tests/Sandbox.Test.Integration/Resources/CompiledModelBoundsTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/CompiledPhysicsBoundsTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/CompiledModelAnimationBoundsTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/CompiledAnimationBoundsTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/BinaryKeyValuesBoundsTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Resources/ModelMeshInfoTests.cs",
		"engine/Tests/Sandbox.Test.Integration/Engine/BorealisVulkanShaderReplacement.cs",
		// Synced Facepunch's private repo into the public one and fetched its build artifacts: this repo builds from source alone
		"engine/Tools/SboxBuild/Steps/SyncPublicRepo.cs",
		"engine/Tools/SboxBuild/Steps/SyncPublicRepoFilter.py",
		"engine/Tools/SboxBuild/Steps/DownloadPublicArtifacts.cs",
		// Builds and validates real action graphs, which Frtbox.ActionGraphs doesn't run (ActionGraph is unsupported)
		"engine/Tests/Sandbox.Test.Integration/ActionGraphs/Access.cs",
		// Facepunch's pull request triage, which dispatches to its private repository with a token only it holds
		".github/workflows/pull_request.yml",
		// Posted the crash report to Facepunch's Sentry project: there is no crash reporting service, and the reporter leaves its report beside the dump
		"engine/Launcher/CrashReporter/SentryClient.cs",
		// The agent skill under s&box's own name, which installing would write over an s&box install's; ours is bootstrap/frtbox
		"engine/Launcher/SboxCli/bootstrap/sbox",
		// s&box's check of what a publish to sbox.game carries; ours, skills/frtbox-exported-content, is made from it for an export, and upstream's edits to it don't reach ours
		"engine/Launcher/SboxCli/skills/sbox-publishing",
		// The .meta of the export wizard's success sound, whose sound upstream doesn't carry; the wizard plays our sounds/editor/exported.wav
		"game/core/sounds/editor/published.wav.meta",
		// Upstream's contributor guide and pull request template, which ask for unit tests and API documentation where applicable; AGENTS.md says how to send a change here
		"CONTRIBUTING.md",
		".github/PULL_REQUEST_TEMPLATE.md",
		// Upstream's issue form asking Facepunch to allow an API in game code: the access rules here are upstream's, kept as they are
		".github/ISSUE_TEMPLATE/whitelist.yml",
		// Listed the files of a compiled map's package for Hammer's agent tools: this engine reads no compiled file
		"engine/Sandbox.Tools/MapEditor/VpkDirectory.cs",
		// Hammer's agent tools, which drive the native Hammer this engine doesn't have. The one that needs no Hammer, a map's conversion to a scene, is ours in Sandbox.Tools/Mcp/MapTools.cs
		"engine/Sandbox.Tools/MapEditor/Mcp",
		// Tests of Facepunch's live backend and CDN (leaderboards, stats, package files and metadata), which the offline services never reach
		"engine/Tests/Sandbox.Test.Engine/Services/LeaderboardTest.cs",
		"engine/Tests/Sandbox.Test.Engine/Services/StatsTest.cs",
		"engine/Tests/Sandbox.Test.Engine/Web/DownloadFile.cs",
		"engine/Tests/Sandbox.Test.Integration/Package/PackageDownload.cs",
		"engine/Tests/Sandbox.Test.Integration/Package/PackageParsing.cs",
		// Facepunch's release pipeline: its storage bucket, Slack and Discord webhooks, build reports to its backend, Sentry releases, signing with its certificate, and uploads of documentation, Steam builds and symbols
		"engine/Tools/SboxBuild/R2.cs",
		"engine/Tools/SboxBuild/Slack.cs",
		"engine/Tools/SboxBuild/Steps/DiscordPost.cs",
		"engine/Tools/SboxBuild/Steps/NotifySlack.cs",
		"engine/Tools/SboxBuild/Steps/ReportBuild.cs",
		"engine/Tools/SboxBuild/Steps/SentryRelease.cs",
		"engine/Tools/SboxBuild/Steps/SignBinaries.cs",
		"engine/Tools/SboxBuild/Steps/UploadDocumentation.cs",
		"engine/Tools/SboxBuild/Steps/UploadSteam.cs",
		"engine/Tools/SboxBuild/Steps/UploadSymbols.cs",
		// Git hooks that fetch upstream's prebuilt binaries again after every pull, and the choice between building the closed native engine and downloading it: this repo builds from source alone
		"engine/Tools/SboxBuild/Steps/InstallGitHooks.cs",
		"engine/Tools/SboxBuild/Steps/PullRequestNative.cs",
		// Valve's entity definitions for the native Hammer, which nothing here reads: entity classes come from C# types
		"game/core/fgd",
		// A sky cubemap of unrecorded origin and the .meta files of it and its generated texture; the default sky names a sky of ours
		"game/core/materials/default/default_cube.pfm",
		"game/core/materials/default/default_cube.pfm.meta",
		"game/core/materials/default/default_cube_pfm_9b8ea60d.generated.vtex.meta",
		// Licence notices of components this engine neither builds nor ships: libraries of the closed native engine, its resource compiler, lightmapper, sound system and tools, upstream's Qt 5 and macOS driver, and proprietary SDKs
		"game/thirdpartylegalnotices/licenses/alembic",
		"game/thirdpartylegalnotices/licenses/amd-compressonator",
		"game/thirdpartylegalnotices/licenses/antlr-3",
		"game/thirdpartylegalnotices/licenses/bc7enc_rdo",
		"game/thirdpartylegalnotices/licenses/dav1d",
		"game/thirdpartylegalnotices/licenses/directx-shader-compiler",
		"game/thirdpartylegalnotices/licenses/directxtex",
		"game/thirdpartylegalnotices/licenses/dr_libs",
		"game/thirdpartylegalnotices/licenses/embree",
		"game/thirdpartylegalnotices/licenses/etc2comp",
		"game/thirdpartylegalnotices/licenses/fidelityfx-sdk",
		"game/thirdpartylegalnotices/licenses/glslang",
		"game/thirdpartylegalnotices/licenses/halton-sampler",
		"game/thirdpartylegalnotices/licenses/ispctexturecompressor",
		"game/thirdpartylegalnotices/licenses/jsoncpp",
		"game/thirdpartylegalnotices/licenses/lame",
		"game/thirdpartylegalnotices/licenses/libcurl",
		"game/thirdpartylegalnotices/licenses/libebur128",
		"game/thirdpartylegalnotices/licenses/libopus",
		"game/thirdpartylegalnotices/licenses/libvpx",
		"game/thirdpartylegalnotices/licenses/libwebm",
		"game/thirdpartylegalnotices/licenses/libwebp",
		"game/thirdpartylegalnotices/licenses/libyuv",
		"game/thirdpartylegalnotices/licenses/lz4",
		"game/thirdpartylegalnotices/licenses/mcpp",
		"game/thirdpartylegalnotices/licenses/mesa-kosmickrisp",
		"game/thirdpartylegalnotices/licenses/minimp4",
		"game/thirdpartylegalnotices/licenses/nvidia-nsight-aftermath",
		"game/thirdpartylegalnotices/licenses/oculus-lipsync",
		"game/thirdpartylegalnotices/licenses/openexr",
		"game/thirdpartylegalnotices/licenses/openimagedenoise",
		"game/thirdpartylegalnotices/licenses/openxr",
		"game/thirdpartylegalnotices/licenses/pffft",
		"game/thirdpartylegalnotices/licenses/qt5",
		"game/thirdpartylegalnotices/licenses/recastnavigation",
		"game/thirdpartylegalnotices/licenses/renderdoc",
		"game/thirdpartylegalnotices/licenses/sentry-native-sdk",
		"game/thirdpartylegalnotices/licenses/sfmt",
		"game/thirdpartylegalnotices/licenses/spirv-headers",
		"game/thirdpartylegalnotices/licenses/spirv-reflect",
		"game/thirdpartylegalnotices/licenses/steam-audio",
		"game/thirdpartylegalnotices/licenses/svt-av1",
		"game/thirdpartylegalnotices/licenses/twemoji-mozilla",
		"game/thirdpartylegalnotices/licenses/volk",
		"game/thirdpartylegalnotices/licenses/vswhere",
		"game/thirdpartylegalnotices/licenses/vulkan-headers",
		"game/thirdpartylegalnotices/licenses/vulkan-memory-allocator",
		"game/thirdpartylegalnotices/licenses/wuffs",
		"game/thirdpartylegalnotices/licenses/zlib",
		"game/thirdpartylegalnotices/licenses/zstd",
		// Tests of the sandbox hooks in Facepunch's own .NET runtime build (a bridged Stream, a pool of its own for package code, escapes of
		// pooled buffers): ours is the stock runtime, which has none, and on it their races write outside their arrays until the test host dies of a corrupted heap
		"engine/Tests/Sandbox.Test.Unit/Compiling/CodeAccess/DeflateStreamEscapeTest.cs",
		"engine/Tests/Sandbox.Test.Unit/Compiling/CodeAccess/DisposeRaceEscapeTest.cs",
		"engine/Tests/Sandbox.Test.Unit/Compiling/CodeAccess/EncoderStepBackAloneTest.cs",
		"engine/Tests/Sandbox.Test.Unit/Compiling/CodeAccess/FrameworkPoolOwnerRaceTest.cs",
		"engine/Tests/Sandbox.Test.Unit/Compiling/CodeAccess/JaggedLoopCloneRaceTest.cs",
		"engine/Tests/Sandbox.Test.Unit/Compiling/CodeAccess/JsonConverterRouteTest.cs",
		"engine/Tests/Sandbox.Test.Unit/Compiling/CodeAccess/StringBuilderRaceTest.cs",
		"engine/Tests/Sandbox.Test.Unit/System/LinqPooledArrayEscapeTest.cs",
		"engine/Tests/Sandbox.Test.Unit/System/LinqPooledArrayRaceTest.cs",
		"engine/Tests/Sandbox.Test.Unit/System/PackageStreamTest.cs",
		"engine/Tests/Sandbox.Test.Unit/System/SharedCodecRaceTest.cs",
		// Checks the assemblies of other games' mounts in game/mounts, which f&rtbox leaves out
		"engine/Tests/Sandbox.Test.Unit/Compiling/MountAssemblyReferenceTest.cs",
		// Upstream's notice for the closed native engine's mimalloc; the one inside Slang's Windows release is covered in licenses/slang
		"game/thirdpartylegalnotices/licenses/mimalloc",
		// Upstream's managed ModelDoc window: its preview of an unsaved edit and its forced compile build a compiled model with the resource compiler, which f&rtbox doesn't have, so it isn't offered and opening a model says its tool is unavailable. Its style sheets, and the tests of its classes, which compile them in
		"game/addons/tools/Code/Editor/ModelDoc",
		"game/addons/editor/assets/styles/modeldoc.scss",
		"game/addons/editor/assets/styles/_modeldoc-nodes.scss",
		"game/addons/editor/assets/styles/_modeldoc-preview.scss",
		"game/addons/editor/assets/styles/_modeldoc-tools.scss",
		"game/addons/editor/assets/styles/_modeldoc-wizards.scss",
		"engine/Tests/Sandbox.Test.Unit/ModelDoc/Managed/ModelDocFeedbackTests.cs",
		"engine/Tests/Sandbox.Test.Unit/ModelDoc/Managed/ModelDocNodeChangesTests.cs",
		"engine/Tests/Sandbox.Test.Unit/ModelDoc/Managed/ModelDocPropertyAdapterTests.cs",
		"engine/Tests/Sandbox.Test.Unit/ModelDoc/Managed/ModelDocSerializedPropertyTests.cs",
		"engine/Tests/Sandbox.Test.Unit/ModelDoc/Managed/ModelDocSheetPresentationTests.cs",
	];

	// Under a removed path and not removed with it: upstream's developer console in its menu addon (the console window,
	// the overlay of recent log lines, the error notice), the overlay a game draws on with its modal system (a notice, a
	// question, a server's password), its text chat, who is talking and the microphone's indicator, subtitles, the
	// loading overlay the editor's played game shows, the settings and key binds page, and the style files they import. Frtbox/MenuSystem.cs beside them hosts them in place of upstream's MenuSystem.cs, and
	// Frtbox/Platform.cs stands in for the platform types they name.
	public static readonly string[] Kept =
	[
		"game/addons/menu/.sbproj",
		"game/addons/menu/Code/_Imports.razor",
		"game/addons/menu/Code/DevUI",
		"game/addons/menu/Code/ModalSystem.cs",
		"game/addons/menu/Code/Modals/BaseModal.cs",
		"game/addons/menu/Code/Modals/QuestionModal.razor",
		"game/addons/menu/Code/Modals/QuestionModal.razor.scss",
		"game/addons/menu/Code/Modals/Settings/KeyBind.razor",
		"game/addons/menu/Code/Modals/Settings/KeyBinds.razor",
		"game/addons/menu/Code/Modals/Settings/KeyBinds.razor.scss",
		"game/addons/menu/Code/Modals/Settings/SettingsFooter.razor",
		"game/addons/menu/Code/Modals/Settings/SettingsFooter.razor.scss",
		"game/addons/menu/Code/Overlay/LoadingRoot.cs",
		"game/addons/menu/Code/Overlay/MenuOverlay.cs",
		"game/addons/menu/Code/Overlay/MenuOverlay.cs.scss",
		"game/addons/menu/Code/Overlay/Overlays/ChatOverlay.razor",
		"game/addons/menu/Code/Overlay/Overlays/ChatOverlay.razor.scss",
		"game/addons/menu/Code/Overlay/Overlays/LoadingOverlay.razor",
		"game/addons/menu/Code/Overlay/Overlays/LoadingOverlay.razor.scss",
		"game/addons/menu/Code/Overlay/Overlays/LoadingView.cs",
		"game/addons/menu/Code/Overlay/Overlays/MicOverlay.razor",
		"game/addons/menu/Code/Overlay/Overlays/MicOverlay.razor.scss",
		"game/addons/menu/Code/Overlay/Overlays/SubtitleOverlay.razor",
		"game/addons/menu/Code/Overlay/Overlays/SubtitleOverlay.razor.scss",
		"game/addons/menu/Code/Overlay/Overlays/VoiceChatOverlay.razor",
		"game/addons/menu/Code/Overlay/Overlays/VoiceChatOverlay.razor.scss",
		"game/addons/menu/Code/Overlay/Toast.razor",
		"game/addons/menu/Code/Overlay/Toast.razor.scss",
		"game/addons/menu/Code/Overlay/ToastArea.razor",
		"game/addons/menu/Code/Platform/PanelHead.razor",
		"game/addons/menu/Code/Platform/PanelHead.razor.scss",
		"game/addons/menu/Code/Platform/PlatformSettings.razor",
		"game/addons/menu/Code/Platform/PlatformSettings.razor.scss",
		"game/addons/menu/Code/Platform/ScrollFade.cs",
		"game/addons/menu/Code/Platform/_platform.scss",
		"game/addons/menu/Code/Settings",
		"game/addons/menu/Code/UI/Chat/ChatPanel.razor",
		"game/addons/menu/Code/UI/Chat/ChatPanel.razor.scss",
		"game/addons/menu/Code/UI/Chat/VoiceChatPanel.razor",
		"game/addons/menu/Code/UI/Chat/VoiceChatPanel.razor.cs",
		"game/addons/menu/Code/UI/Chat/VoiceChatPanel.razor.scss",
		"game/addons/menu/Code/UI/Chat/VoiceChatRow.razor",
		"game/addons/menu/Code/UI/Chat/VoiceChatRow.razor.scss",
		"game/addons/menu/Code/styles/_button.scss",
		"game/addons/menu/Code/styles/_chat.scss",
		"game/addons/menu/Code/styles/_front.scss",
		"game/addons/menu/Code/styles/_icons.scss",
		"game/addons/menu/Code/styles/_modal.scss",
		"game/addons/menu/Code/styles/_popup.scss",
		"game/addons/menu/Code/styles/_settingsrows.scss",
		"game/addons/menu/Code/styles/_theme.scss",
		"game/addons/menu/Code/styles/_vars.scss",
		"game/addons/menu/Code/styles/form.scss",
		"game/addons/menu/Code/styles/form/_checkbox.scss",
		"game/addons/menu/Code/styles/form/_switch.scss",
	];

	public sealed record Result( string Operation, IReadOnlyList<string> Deleted, IReadOnlyList<string> LeftConflicted, IReadOnlyList<(string From, string To)> Renamed, IReadOnlyList<string> New )
	{
		public IReadOnlyList<string> Kept { get; init; } = [];

		public IReadOnlyList<string> ReplacedNewDeleted { get; init; } = [];

		public IReadOnlyList<string> Paired { get; init; } = [];
	}

	public static bool Covers( IEnumerable<string> removed, string path ) =>
		removed.Select( x => x.Replace( '\\', '/' ).TrimEnd( '/' ) )
			.Any( x => path == x || path.StartsWith( x + "/", StringComparison.Ordinal ) );

	public static bool Covers( IEnumerable<string> removed, IEnumerable<string> kept, string path ) => Covers( removed, path ) && !Covers( kept, path );

	public static Result Resolve( string directory, IReadOnlyList<string> removed, IReadOnlyList<string> replaced = null, IReadOnlyList<string> stays = null )
	{
		removed = [.. removed.Select( x => x.Replace( '\\', '/' ).TrimEnd( '/' ) )];
		replaced = [.. (replaced ?? []).Select( x => x.Replace( '\\', '/' ).TrimEnd( '/' ) )];
		stays ??= [];
		var repo = Git( directory, null, "rev-parse", "--show-toplevel" ).Trim();
		var head = Git( repo, null, "rev-parse", "--verify", "-q", "HEAD" ).Trim();

		// A rebase keeps the tip it started from in its own state folder: ORIG_HEAD is overwritten by any reset made while it's stopped.
		var (operation, baseline) = Operation( repo, head );
		if ( operation is null )
			throw new InvalidOperationException( "No rebase, cherry-pick or merge is in progress." );

		// ls-files -u: "<mode> <object> <stage>\t<path>", one entry per stage present
		var stages = new Dictionary<string, HashSet<char>>( StringComparer.Ordinal );
		var common = new Dictionary<string, string>( StringComparer.Ordinal );
		foreach ( var entry in Git( repo, null, "ls-files", "-u", "-z" ).Split( '\0', StringSplitOptions.RemoveEmptyEntries ) )
		{
			var tab = entry.IndexOf( '\t' );
			var path = entry[(tab + 1)..];
			if ( !stages.TryGetValue( path, out var set ) ) stages[path] = set = [];
			set.Add( entry[tab - 1] );
			if ( entry[tab - 1] == '1' ) common[path] = entry.Split( ' ' )[1];
		}

		// Ours is stage 3 in a rebase or cherry-pick and stage 2 in a merge; where ours has no file, it goes.
		var ours = operation == "merge" ? '2' : '3';
		var kept = stages.Where( x => Covers( replaced, x.Key ) && !Covers( removed, stays, x.Key ) ).OrderBy( x => x.Key, StringComparer.Ordinal ).ToList();
		foreach ( var (path, present) in kept )
		{
			if ( present.Contains( ours ) )
			{
				Git( repo, null, "--literal-pathspecs", "checkout", operation == "merge" ? "--ours" : "--theirs", "--", path );
				// -f: a replaced path can sit in an ignored folder (game/bin/assettypes.txt)
				Git( repo, null, "--literal-pathspecs", "add", "-f", "--", path );
			}
			else Git( repo, null, "--literal-pathspecs", "rm", "-q", "--", path );
		}
		foreach ( var path in kept.Select( x => x.Key ) ) stages.Remove( path );

		var ourTip = OurTip( repo, operation, head );
		var replacedNew = Files( repo, replaced, null ).Except( Files( repo, replaced, ourTip ) ).Order( StringComparer.Ordinal ).ToList();
		if ( replacedNew.Count > 0 )
			Git( repo, string.Join( '\0', replacedNew ), "--literal-pathspecs", "rm", "-q", "-f", "--pathspec-from-file=-", "--pathspec-file-nul" );

		var covered = stages.Where( x => Covers( removed, stays, x.Key ) ).ToList();
		var deleted = covered.Where( x => !(x.Value.Contains( '2' ) && x.Value.Contains( '3' )) ).Select( x => x.Key ).Order( StringComparer.Ordinal ).ToList();
		var left = covered.Select( x => x.Key ).Except( deleted ).Order( StringComparer.Ordinal ).ToList();

		if ( deleted.Count > 0 )
			Git( repo, string.Join( '\0', deleted ), "--literal-pathspecs", "rm", "-q", "--pathspec-from-file=-", "--pathspec-file-nul" );

		// Git pairs a removed file with a file of ours that reads like it (one MIT notice and another) and stops on ours as renamed from a file the other side deleted: a conflict at a path the common ancestor never had, whose ancestor version is a removed file's. Ours stays.
		var theirs = ours == '2' ? '3' : '2';
		var candidates = stages.Where( x => x.Value.Contains( '1' ) && x.Value.Contains( ours ) && !x.Value.Contains( theirs ) && !Covers( removed, stays, x.Key ) ).Select( x => x.Key ).ToList();
		var paired = new List<string>();
		if ( candidates.Count > 0 )
		{
			// ls-tree -r: "<mode> <type> <object>\t<path>"
			var gone = Git( repo, null, ["--literal-pathspecs", "ls-tree", "-r", "-z", baseline, "--", .. removed] )
				.Split( '\0', StringSplitOptions.RemoveEmptyEntries ).Where( x => !Covers( stays, x[(x.IndexOf( '\t' ) + 1)..] ) ).Select( x => x[..x.IndexOf( '\t' )].Split( ' ' )[2] ).ToHashSet( StringComparer.Ordinal );
			paired = [.. candidates.Except( Files( repo, candidates, baseline ) ).Where( x => gone.Contains( common[x] ) ).Order( StringComparer.Ordinal )];

			// -f: .gitignore ignores everything it doesn't whitelist, and git add refuses an ignored path even when it is in the index
			if ( paired.Count > 0 )
				Git( repo, string.Join( '\0', paired ), "--literal-pathspecs", "add", "-f", "--pathspec-from-file=-", "--pathspec-file-nul" );
		}

		// Not ours either: a merge's baseline is upstream's, which lacks our own files under a removed path (game/addons/menu/Code/Frtbox)
		var tracked = Files( repo, removed, null ).Where( x => !Covers( stays, x ) ).Except( left ).Except( Files( repo, removed, baseline ) ).Except( Files( repo, removed, ourTip ) ).ToList();

		// diff -z --name-status: "R<score>\0<from>\0<to>\0"
		var renamed = new List<(string From, string To)>();
		var diff = Git( repo, null, ["--literal-pathspecs", "diff", "-z", "--name-status", "-M", "--diff-filter=R", baseline, head, "--", .. removed] ).Split( '\0' );
		for ( var i = 0; i + 2 < diff.Length; i += 3 )
		{
			if ( tracked.Contains( diff[i + 2] ) ) renamed.Add( (diff[i + 1], diff[i + 2]) );
		}

		return new Result( operation, deleted, left, renamed, tracked.Except( renamed.Select( x => x.To ) ).ToList() )
		{
			Kept = [.. kept.Select( x => x.Key )],
			ReplacedNewDeleted = replacedNew,
			Paired = paired,
		};
	}

	public sealed record StripOutcome( string Commit, string Upstream, string Fork, IReadOnlyList<string> ChangedUpstream, IReadOnlyList<(string From, string To)> MovedUpstream, IReadOnlyList<string> UnmarkedUpstream );

	public static StripOutcome Strip( string directory, string upstream, IReadOnlyList<string> removed, IReadOnlyList<string> replaced, IReadOnlyList<string> marks = null, IReadOnlyList<string> stays = null )
	{
		var repo = Git( directory, null, "rev-parse", "--show-toplevel" ).Trim();
		var target = Git( repo, null, "rev-parse", "--verify", upstream + "^{commit}" ).Trim();
		var fork = Git( repo, null, "merge-base", "HEAD", target ).Trim();
		var changed = replaced.Count == 0 ? []
			: Git( repo, null, ["--literal-pathspecs", "diff", "--name-only", "-z", fork, target, "--", .. replaced] )
				.Split( '\0', StringSplitOptions.RemoveEmptyEntries ).Order( StringComparer.Ordinal ).ToList();
		var moved = MovedAlong( repo, fork, target, replaced );
		var message = $"Upstream {target[..10]} without the paths f&rtbox removes or replaces\n\n"
			+ $"The tree of upstream's {target} less every path in RemovedUpstreamPaths (but its Kept) and ReplacedUpstreamPaths (and where upstream "
			+ "moved a replaced one), so that merging it never writes a file f&rtbox removes, or the text of a shader carrying "
			+ "Valve's copyright, into a working tree. Upstream's commit is this one's parent, so it is an ancestor of the merge.";
		var commit = WithoutReplaced( repo, target, [.. removed, .. replaced, .. moved.Select( x => x.To )], message, stays );
		return new StripOutcome( commit, target, fork, changed, moved, Unmarked( repo, target, replaced, moved, marks ) );
	}

	internal static List<string> Unmarked( string repo, string target, IReadOnlyList<string> replaced, IReadOnlyList<(string From, string To)> moved, IReadOnlyList<string> marks )
	{
		if ( marks is null || marks.Count == 0 ) return [];
		var at = replaced.Select( path => moved.FirstOrDefault( m => m.From == path ).To ?? path )
			.Where( path => path.EndsWith( ".shader", StringComparison.OrdinalIgnoreCase ) ).ToList();
		if ( at.Count == 0 ) return [];

		var present = Git( repo, null, ["--literal-pathspecs", "ls-tree", "-r", "-z", "--name-only", target, "--", .. at] )
			.Split( '\0', StringSplitOptions.RemoveEmptyEntries );
		if ( present.Length == 0 ) return [];

		// Exit 1 is git grep finding nothing; any other failure throws, so a broken search never reads as "unmarked"
		var marked = Git( repo, null, null, [0, 1], ["--literal-pathspecs", "grep", "-l", "-I", "-i", "-P", .. marks.SelectMany( m => new[] { "-e", m } ), target, "--", .. present] )
			.Split( '\n', StringSplitOptions.RemoveEmptyEntries ).Select( line => line[(target.Length + 1)..] ).ToHashSet( StringComparer.Ordinal );
		return [.. present.Where( path => !marked.Contains( path ) ).Order( StringComparer.Ordinal )];
	}

	// Followed commit by commit: a path upstream moves and then edits can end up too unlike its old self for rename detection over the whole range.
	internal static List<(string From, string To)> MovedAlong( string repo, string fork, string target, IReadOnlyList<string> replaced )
	{
		if ( replaced.Count == 0 ) return [];
		var original = replaced.ToDictionary( x => x, x => x, StringComparer.Ordinal );
		var fields = Git( repo, null, "-c", "diff.renameLimit=0", "log", "--reverse", "-M", "--diff-filter=R", "--name-status", "-z", "--format=", $"{fork}..{target}" ).Split( '\0' );
		// -z: "R<score>", the old path and the new one, each its own field; commits are separated by empty fields
		for ( var i = 0; i + 2 < fields.Length; i++ )
		{
			var status = fields[i].Trim( '\n' );
			if ( status.Length < 2 || status[0] != 'R' || !char.IsAsciiDigit( status[1] ) ) continue;
			var (from, to) = (fields[i + 1], fields[i + 2]);
			i += 2;
			if ( !original.Remove( from, out var start ) ) continue;
			original[to] = start;
		}

		var present = Git( repo, null, ["--literal-pathspecs", "ls-tree", "-r", "-z", "--name-only", target, "--", .. original.Keys] )
			.Split( '\0', StringSplitOptions.RemoveEmptyEntries ).ToHashSet( StringComparer.Ordinal );
		return [.. original.Where( x => x.Key != x.Value && present.Contains( x.Key ) ).Select( x => (x.Value, x.Key) ).OrderBy( x => x.Value, StringComparer.Ordinal )];
	}

	internal static List<(string From, string To)> MovedPaths( string repo, string fork, string target, IReadOnlyList<string> replaced )
	{
		if ( replaced.Count == 0 ) return [];
		var ours = replaced.ToHashSet( StringComparer.Ordinal );
		var fields = Git( repo, null, "diff", "-M", "--name-status", "-z", "--diff-filter=R", fork, target ).Split( '\0' );
		var moved = new List<(string From, string To)>();
		// -z: "R<score>", the old path and the new one, each its own field
		for ( var i = 0; i + 2 < fields.Length; i += 3 )
		{
			if ( fields[i].StartsWith( 'R' ) && ours.Contains( fields[i + 1] ) ) moved.Add( (fields[i + 1], fields[i + 2]) );
		}
		return moved;
	}

	static string OurTip( string repo, string operation, string head )
	{
		if ( operation == "rebase" )
		{
			foreach ( var folder in new[] { "rebase-merge", "rebase-apply" } )
			{
				var origHead = Path.Combine( Git( repo, null, "rev-parse", "--path-format=absolute", "--git-path", folder ).Trim(), "orig-head" );
				if ( File.Exists( origHead ) ) return File.ReadAllText( origHead ).Trim();
			}
		}
		if ( operation == "cherry-pick" ) return Git( repo, null, "rev-parse", "CHERRY_PICK_HEAD" ).Trim();
		return head;
	}

	// A temporary index, so nothing of upstream's under the replaced paths is ever written to the working tree or the real index.
	public static string WithoutReplaced( string repo, string upstream, IReadOnlyList<string> replaced, string message, IReadOnlyList<string> stays = null )
	{
		var index = Path.Combine( Path.GetTempPath(), $"frtbox-scrub-{Guid.NewGuid():N}.index" );
		var environment = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = index };
		try
		{
			Git( repo, null, environment, "read-tree", upstream );
			if ( replaced.Count > 0 )
				Git( repo, null, environment, ["--literal-pathspecs", "rm", "--cached", "-r", "-q", "-f", "--ignore-unmatch", "--", .. replaced] );
			// ls-tree's lines are update-index's: upstream's entries for what stays, back in the index
			if ( stays is { Count: > 0 } )
				Git( repo, Git( repo, null, ["--literal-pathspecs", "ls-tree", "-r", "-z", upstream, "--", .. stays] ), environment, "update-index", "-z", "--index-info" );
			var tree = Git( repo, null, environment, "write-tree" ).Trim();
			return Git( repo, null, "commit-tree", tree, "-p", upstream, "-m", message ).Trim();
		}
		finally { File.Delete( index ); }
	}

	static (string Operation, string Baseline) Operation( string repo, string head )
	{
		foreach ( var folder in new[] { "rebase-merge", "rebase-apply" } )
		{
			var state = Git( repo, null, "rev-parse", "--path-format=absolute", "--git-path", folder ).Trim();
			var origHead = Path.Combine( state, "orig-head" );
			if ( File.Exists( origHead ) )
				return ("rebase", Git( repo, null, "merge-base", File.ReadAllText( origHead ).Trim(), head ).Trim());
		}

		if ( TryGit( repo, "rev-parse", "-q", "--verify", "MERGE_HEAD" ) is { } merge )
			return ("merge", Git( repo, null, "merge-base", merge.Trim(), head ).Trim());

		if ( TryGit( repo, "rev-parse", "-q", "--verify", "CHERRY_PICK_HEAD" ) is not null )
			return ("cherry-pick", head);

		return (null, null);
	}

	static IEnumerable<string> Files( string repo, IReadOnlyList<string> removed, string commit )
	{
		if ( removed.Count == 0 ) return [];
		string[] list = commit is null ? ["ls-files", "-z"] : ["ls-tree", "-r", "-z", "--name-only", commit];
		return Git( repo, null, ["--literal-pathspecs", .. list, "--", .. removed] ).Split( '\0', StringSplitOptions.RemoveEmptyEntries ).Distinct();
	}

	internal static string TryGit( string repo, params string[] args )
	{
		try { return Git( repo, null, args ); }
		catch ( InvalidOperationException ) { return null; }
	}

	static string Git( string repo, string input, params string[] args ) => Git( repo, input, null, args );

	internal static string Git( string repo, string input, Dictionary<string, string> environment, params string[] args ) => Git( repo, input, environment, [0], args );

	static string Git( string repo, string input, Dictionary<string, string> environment, int[] success, string[] args )
	{
		var start = new ProcessStartInfo( "git" )
		{
			WorkingDirectory = repo,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			CreateNoWindow = true,
			// Git's paths are UTF-8; the default is the console's code page on Windows
			StandardInputEncoding = new System.Text.UTF8Encoding( false ),
			StandardOutputEncoding = new System.Text.UTF8Encoding( false ),
			StandardErrorEncoding = new System.Text.UTF8Encoding( false ),
		};
		foreach ( var arg in args ) start.ArgumentList.Add( arg );
		foreach ( var (key, value) in environment ?? [] ) start.Environment[key] = value;

		using var process = Process.Start( start ) ?? throw new InvalidOperationException( "Couldn't start git" );
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		if ( input is not null ) process.StandardInput.Write( input );
		process.StandardInput.Close();

		if ( !process.WaitForExit( TimeSpan.FromMinutes( 2 ) ) )
		{
			process.Kill( true );
			throw new TimeoutException( $"git {string.Join( ' ', args )} timed out" );
		}

		if ( !success.Contains( process.ExitCode ) )
			throw new InvalidOperationException( $"git {string.Join( ' ', args )} failed ({process.ExitCode}): {error.Result.Trim()}" );

		return output.Result;
	}
}
