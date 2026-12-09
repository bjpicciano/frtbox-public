using System;
using System.Runtime.InteropServices;

namespace Frtbox.Backend.Steam.Native;

// Interface accessors carry their version in the export name; the init calls' version lists must name the same versions. C++ bool is one byte.
internal static unsafe class Api
{
	public const string SdkVersion = "1.65";

	public const string ClientInterfaceVersions =
		"SteamUtils011\0SteamNetworkingUtils004\0STEAMAPPS_INTERFACE_VERSION009\0SteamFriends018\0STEAMINVENTORY_INTERFACE_V003\0" +
		"SteamMatchMakingServers003\0SteamMatchMaking009\0SteamNetworkingMessages002\0SteamNetworkingSockets013\0" +
		"STEAMSCREENSHOTS_INTERFACE_VERSION003\0SteamUser023\0\0";

	public const string GameServerInterfaceVersions =
		"SteamUtils011\0SteamNetworkingUtils004\0SteamGameServer015\0SteamGameServerStats001\0STEAMHTTP_INTERFACE_VERSION003\0" +
		"STEAMINVENTORY_INTERFACE_V003\0SteamNetworking006\0SteamNetworkingMessages002\0SteamNetworkingSockets013\0" +
		"STEAMUGC_INTERFACE_VERSION021\0\0";

	public static delegate* unmanaged< byte*, byte*, int > SteamInternal_SteamAPI_Init;
	public static delegate* unmanaged< void > SteamAPI_Shutdown;
	public static delegate* unmanaged< byte > SteamAPI_IsSteamRunning;
	public static delegate* unmanaged< int > SteamAPI_GetHSteamPipe;
	public static delegate* unmanaged< int > SteamGameServer_GetHSteamPipe;
	public static delegate* unmanaged< uint, ushort, ushort, int, byte*, byte*, byte*, int > SteamInternal_GameServer_Init_V2;
	public static delegate* unmanaged< void > SteamGameServer_Shutdown;
	public static delegate* unmanaged< void > SteamAPI_ManualDispatch_Init;
	public static delegate* unmanaged< int, void > SteamAPI_ManualDispatch_RunFrame;
	public static delegate* unmanaged< int, CallbackMsg*, byte > SteamAPI_ManualDispatch_GetNextCallback;
	public static delegate* unmanaged< int, void > SteamAPI_ManualDispatch_FreeLastCallback;
	public static delegate* unmanaged< int, ulong, void*, int, int, byte*, byte > SteamAPI_ManualDispatch_GetAPICallResult;

	public static delegate* unmanaged< IntPtr > SteamUser;
	public static delegate* unmanaged< IntPtr > SteamFriends;
	public static delegate* unmanaged< IntPtr > SteamUtils;
	public static delegate* unmanaged< IntPtr > SteamGameServerUtils;
	public static delegate* unmanaged< IntPtr > SteamApps;
	public static delegate* unmanaged< IntPtr > SteamMatchmaking;
	public static delegate* unmanaged< IntPtr > SteamMatchmakingServers;
	public static delegate* unmanaged< IntPtr > SteamGameServer;
	public static delegate* unmanaged< IntPtr > SteamNetworkingSockets;
	public static delegate* unmanaged< IntPtr > SteamGameServerNetworkingSockets;
	public static delegate* unmanaged< IntPtr > SteamNetworkingUtils;
	public static delegate* unmanaged< IntPtr > SteamNetworkingMessages;
	public static delegate* unmanaged< IntPtr > SteamGameServerNetworkingMessages;
	public static delegate* unmanaged< IntPtr > SteamInventory;
	public static delegate* unmanaged< IntPtr > SteamGameServerInventory;
	public static delegate* unmanaged< IntPtr > SteamScreenshots;
	public static delegate* unmanaged< IntPtr > SteamGameServerUGC;

	public static delegate* unmanaged< IntPtr, byte > User_BLoggedOn;
	public static delegate* unmanaged< IntPtr, ulong > User_GetSteamID;
	public static delegate* unmanaged< IntPtr, void*, int, uint*, SteamNetworkingIdentity*, uint > User_GetAuthSessionTicket;
	public static delegate* unmanaged< IntPtr, void*, int, ulong, int > User_BeginAuthSession;
	public static delegate* unmanaged< IntPtr, ulong, void > User_EndAuthSession;
	public static delegate* unmanaged< IntPtr, uint, void > User_CancelAuthTicket;

	public static delegate* unmanaged< IntPtr, byte* > Friends_GetPersonaName;
	public static delegate* unmanaged< IntPtr, int, int > Friends_GetFriendCount;
	public static delegate* unmanaged< IntPtr, int, int, ulong > Friends_GetFriendByIndex;
	public static delegate* unmanaged< IntPtr, ulong, int > Friends_GetFriendRelationship;
	public static delegate* unmanaged< IntPtr, ulong, int > Friends_GetFriendPersonaState;
	public static delegate* unmanaged< IntPtr, ulong, byte* > Friends_GetFriendPersonaName;
	public static delegate* unmanaged< IntPtr, ulong, void*, byte > Friends_GetFriendGamePlayed;
	public static delegate* unmanaged< IntPtr, ulong, byte* > Friends_GetPlayerNickname;
	public static delegate* unmanaged< IntPtr, byte*, ulong, void > Friends_ActivateGameOverlayToUser;
	public static delegate* unmanaged< IntPtr, byte*, int, void > Friends_ActivateGameOverlayToWebPage;
	public static delegate* unmanaged< IntPtr, ulong, void > Friends_ActivateGameOverlayInviteDialog;
	public static delegate* unmanaged< IntPtr, ulong, int > Friends_GetSmallFriendAvatar;
	public static delegate* unmanaged< IntPtr, ulong, int > Friends_GetMediumFriendAvatar;
	public static delegate* unmanaged< IntPtr, ulong, int > Friends_GetLargeFriendAvatar;
	public static delegate* unmanaged< IntPtr, ulong, byte, byte > Friends_RequestUserInformation;
	public static delegate* unmanaged< IntPtr, byte*, byte*, byte > Friends_SetRichPresence;
	public static delegate* unmanaged< IntPtr, void > Friends_ClearRichPresence;
	public static delegate* unmanaged< IntPtr, ulong, byte*, byte* > Friends_GetFriendRichPresence;
	public static delegate* unmanaged< IntPtr, ulong, byte*, byte > Friends_InviteUserToGame;
	public static delegate* unmanaged< IntPtr, ulong, ulong > Friends_RequestEquippedProfileItems;
	public static delegate* unmanaged< IntPtr, ulong, int, int, byte* > Friends_GetProfileItemPropertyString;

	public static delegate* unmanaged< IntPtr, int, uint*, uint*, byte > Utils_GetImageSize;
	public static delegate* unmanaged< IntPtr, int, byte*, int, byte > Utils_GetImageRGBA;
	public static delegate* unmanaged< IntPtr, uint > Utils_GetAppID;
	public static delegate* unmanaged< IntPtr, byte > Utils_IsOverlayEnabled;
	public static delegate* unmanaged< IntPtr, int > Utils_IsRunningOnSteamHardware;
	public static delegate* unmanaged< IntPtr, uint, byte > Utils_InitFilterText;
	public static delegate* unmanaged< IntPtr, int, ulong, byte*, byte*, uint, int > Utils_FilterText;

	public static delegate* unmanaged< IntPtr, uint, byte > Apps_BIsSubscribedApp;
	public static delegate* unmanaged< IntPtr, uint, byte > Apps_BIsDlcInstalled;
	public static delegate* unmanaged< IntPtr, uint, byte*, uint, uint > Apps_GetAppInstallDir;
	public static delegate* unmanaged< IntPtr, uint, byte > Apps_BIsAppInstalled;
	public static delegate* unmanaged< IntPtr, byte*, int, int > Apps_GetLaunchCommandLine;

	public static delegate* unmanaged< IntPtr, ulong > Mm_RequestLobbyList;
	public static delegate* unmanaged< IntPtr, byte*, byte*, int, void > Mm_AddRequestLobbyListStringFilter;
	public static delegate* unmanaged< IntPtr, int, void > Mm_AddRequestLobbyListFilterSlotsAvailable;
	public static delegate* unmanaged< IntPtr, int, void > Mm_AddRequestLobbyListDistanceFilter;
	public static delegate* unmanaged< IntPtr, int, void > Mm_AddRequestLobbyListResultCountFilter;
	public static delegate* unmanaged< IntPtr, int, ulong > Mm_GetLobbyByIndex;
	public static delegate* unmanaged< IntPtr, int, int, ulong > Mm_CreateLobby;
	public static delegate* unmanaged< IntPtr, ulong, ulong > Mm_JoinLobby;
	public static delegate* unmanaged< IntPtr, ulong, void > Mm_LeaveLobby;
	public static delegate* unmanaged< IntPtr, ulong, ulong, byte > Mm_InviteUserToLobby;
	public static delegate* unmanaged< IntPtr, ulong, int > Mm_GetNumLobbyMembers;
	public static delegate* unmanaged< IntPtr, ulong, int, ulong > Mm_GetLobbyMemberByIndex;
	public static delegate* unmanaged< IntPtr, ulong, byte*, byte* > Mm_GetLobbyData;
	public static delegate* unmanaged< IntPtr, ulong, byte*, byte*, byte > Mm_SetLobbyData;
	public static delegate* unmanaged< IntPtr, ulong, int > Mm_GetLobbyDataCount;
	public static delegate* unmanaged< IntPtr, ulong, int, byte*, int, byte*, int, byte > Mm_GetLobbyDataByIndex;
	public static delegate* unmanaged< IntPtr, ulong, byte*, byte > Mm_DeleteLobbyData;
	public static delegate* unmanaged< IntPtr, ulong, ulong, byte*, byte* > Mm_GetLobbyMemberData;
	public static delegate* unmanaged< IntPtr, ulong, byte*, byte*, void > Mm_SetLobbyMemberData;
	public static delegate* unmanaged< IntPtr, ulong, void*, int, byte > Mm_SendLobbyChatMsg;
	public static delegate* unmanaged< IntPtr, ulong, int, ulong*, void*, int, int*, int > Mm_GetLobbyChatEntry;
	public static delegate* unmanaged< IntPtr, ulong, byte > Mm_RequestLobbyData;
	public static delegate* unmanaged< IntPtr, ulong, int, byte > Mm_SetLobbyMemberLimit;
	public static delegate* unmanaged< IntPtr, ulong, int > Mm_GetLobbyMemberLimit;
	public static delegate* unmanaged< IntPtr, ulong, int, byte > Mm_SetLobbyType;
	public static delegate* unmanaged< IntPtr, ulong, ulong > Mm_GetLobbyOwner;
	public static delegate* unmanaged< IntPtr, ulong, ulong, byte > Mm_SetLobbyOwner;

	public static delegate* unmanaged< IntPtr, uint, MatchMakingKeyValuePair**, uint, IntPtr, IntPtr > Mms_RequestInternetServerList;
	public static delegate* unmanaged< IntPtr, uint, IntPtr, IntPtr > Mms_RequestLANServerList;
	public static delegate* unmanaged< IntPtr, IntPtr, void > Mms_ReleaseRequest;
	public static delegate* unmanaged< IntPtr, IntPtr, int, byte* > Mms_GetServerDetails;

	public static delegate* unmanaged< IntPtr, byte*, void > Gs_SetProduct;
	public static delegate* unmanaged< IntPtr, byte*, void > Gs_SetGameDescription;
	public static delegate* unmanaged< IntPtr, byte*, void > Gs_SetModDir;
	public static delegate* unmanaged< IntPtr, byte, void > Gs_SetDedicatedServer;
	public static delegate* unmanaged< IntPtr, byte*, void > Gs_LogOn;
	public static delegate* unmanaged< IntPtr, void > Gs_LogOnAnonymous;
	public static delegate* unmanaged< IntPtr, void > Gs_LogOff;
	public static delegate* unmanaged< IntPtr, byte > Gs_BLoggedOn;
	public static delegate* unmanaged< IntPtr, ulong > Gs_GetSteamID;
	public static delegate* unmanaged< IntPtr, int, void > Gs_SetMaxPlayerCount;
	public static delegate* unmanaged< IntPtr, int, void > Gs_SetBotPlayerCount;
	public static delegate* unmanaged< IntPtr, byte*, void > Gs_SetServerName;
	public static delegate* unmanaged< IntPtr, byte*, void > Gs_SetMapName;
	public static delegate* unmanaged< IntPtr, byte, void > Gs_SetPasswordProtected;
	public static delegate* unmanaged< IntPtr, byte*, void > Gs_SetGameTags;
	public static delegate* unmanaged< IntPtr, byte, void > Gs_SetAdvertiseServerActive;
	public static delegate* unmanaged< IntPtr, void*, int, ulong, int > Gs_BeginAuthSession;
	public static delegate* unmanaged< IntPtr, ulong, void > Gs_EndAuthSession;
	public static delegate* unmanaged< IntPtr, SteamIPAddress > Gs_GetPublicIP;

	public static delegate* unmanaged< IntPtr, SteamNetworkingIPAddr*, int, void*, uint > Ns_CreateListenSocketIP;
	public static delegate* unmanaged< IntPtr, SteamNetworkingIPAddr*, int, void*, uint > Ns_ConnectByIPAddress;
	public static delegate* unmanaged< IntPtr, int, int, void*, uint > Ns_CreateListenSocketP2P;
	public static delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, int, int, void*, uint > Ns_ConnectP2P;
	public static delegate* unmanaged< IntPtr, uint, int > Ns_AcceptConnection;
	public static delegate* unmanaged< IntPtr, uint, int, byte*, byte, byte > Ns_CloseConnection;
	public static delegate* unmanaged< IntPtr, uint, byte > Ns_CloseListenSocket;
	public static delegate* unmanaged< IntPtr, int, IntPtr*, long*, byte, void > Ns_SendMessages;
	public static delegate* unmanaged< IntPtr, uint, IntPtr*, int, int > Ns_ReceiveMessagesOnConnection;
	public static delegate* unmanaged< IntPtr, uint, byte*, byte > Ns_GetConnectionInfo;
	public static delegate* unmanaged< IntPtr, uint, SteamNetConnectionRealTimeStatus*, int, void*, int > Ns_GetConnectionRealTimeStatus;
	public static delegate* unmanaged< IntPtr, uint, SteamNetworkingIPAddr*, byte > Ns_GetListenSocketAddress;
	public static delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, byte > Ns_GetIdentity;
	public static delegate* unmanaged< IntPtr, int > Ns_InitAuthentication;
	public static delegate* unmanaged< IntPtr, uint > Ns_CreatePollGroup;
	public static delegate* unmanaged< IntPtr, uint, byte > Ns_DestroyPollGroup;
	public static delegate* unmanaged< IntPtr, uint, uint, byte > Ns_SetConnectionPollGroup;
	public static delegate* unmanaged< IntPtr, uint, IntPtr*, int, int > Ns_ReceiveMessagesOnPollGroup;
	public static delegate* unmanaged< IntPtr, int, byte > Ns_BeginAsyncRequestFakeIP;
	public static delegate* unmanaged< IntPtr, int, int, void*, uint > Ns_CreateListenSocketP2PFakeIP;

	public static delegate* unmanaged< IntPtr, int, SteamNetworkingMessage* > Nu_AllocateMessage;
	public static delegate* unmanaged< IntPtr, void > Nu_InitRelayNetworkAccess;
	public static delegate* unmanaged< IntPtr, byte*, int > Nu_GetRelayNetworkStatus;
	public static delegate* unmanaged< IntPtr, byte*, float > Nu_GetLocalPingLocation;
	public static delegate* unmanaged< IntPtr, byte*, int > Nu_EstimatePingTimeFromLocalHost;
	public static delegate* unmanaged< IntPtr, byte*, byte*, int, void > Nu_ConvertPingLocationToString;
	public static delegate* unmanaged< IntPtr, byte*, byte*, byte > Nu_ParsePingLocationString;
	public static delegate* unmanaged< IntPtr, int, delegate* unmanaged< int, byte*, void >, void > Nu_SetDebugOutputFunction;
	public static delegate* unmanaged< IntPtr, int, int, byte > Nu_SetGlobalConfigValueInt32;
	public static delegate* unmanaged< IntPtr, int, float, byte > Nu_SetGlobalConfigValueFloat;
	public static delegate* unmanaged< SteamNetworkingIPAddr*, byte*, uint, byte, void > IPAddr_ToString;
	public static delegate* unmanaged< SteamNetworkingIPAddr*, byte*, byte > IPAddr_ParseString;
	public static delegate* unmanaged< SteamNetworkingIdentity*, byte*, uint, void > Identity_ToString;
	public static delegate* unmanaged< SteamNetworkingMessage*, void > Message_Release;

	public static delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, void*, uint, int, int, int > Nm_SendMessageToUser;
	public static delegate* unmanaged< IntPtr, int, IntPtr*, int, int > Nm_ReceiveMessagesOnChannel;
	public static delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, byte > Nm_AcceptSessionWithUser;
	public static delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, int, byte > Nm_CloseChannelWithUser;
	public static delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, byte > Nm_CloseSessionWithUser;
	public static delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, byte*, SteamNetConnectionRealTimeStatus*, int > Nm_GetSessionConnectionInfo;

	public static delegate* unmanaged< IntPtr, int, int > Inv_GetResultStatus;
	public static delegate* unmanaged< IntPtr, int, SteamItemDetails*, uint*, byte > Inv_GetResultItems;
	public static delegate* unmanaged< IntPtr, int, uint, byte*, byte*, uint*, byte > Inv_GetResultItemProperty;
	public static delegate* unmanaged< IntPtr, int, void > Inv_DestroyResult;
	public static delegate* unmanaged< IntPtr, int*, byte > Inv_GetAllItems;
	public static delegate* unmanaged< IntPtr, int, void*, uint*, byte > Inv_SerializeResult;
	public static delegate* unmanaged< IntPtr, int*, void*, uint, byte, byte > Inv_DeserializeResult;
	public static delegate* unmanaged< IntPtr, byte > Inv_LoadItemDefinitions;
	public static delegate* unmanaged< IntPtr, int*, uint*, byte > Inv_GetItemDefinitionIDs;
	public static delegate* unmanaged< IntPtr, int, byte*, byte*, uint*, byte > Inv_GetItemDefinitionProperty;

	public static delegate* unmanaged< IntPtr, void*, uint, int, int, uint > Screenshots_WriteScreenshot;
	public static delegate* unmanaged< IntPtr, uint, byte*, byte > Ugc_BInitWorkshopForGameServer;

	internal static string Resolve( IntPtr lib )
	{
		string missing = null;

		void* E( string name )
		{
			if ( NativeLibrary.TryGetExport( lib, name, out var address ) ) return (void*)address;
			missing ??= name;
			return null;
		}

		SteamInternal_SteamAPI_Init = (delegate* unmanaged< byte*, byte*, int >)E( "SteamInternal_SteamAPI_Init" );
		SteamAPI_Shutdown = (delegate* unmanaged< void >)E( "SteamAPI_Shutdown" );
		SteamAPI_IsSteamRunning = (delegate* unmanaged< byte >)E( "SteamAPI_IsSteamRunning" );
		SteamAPI_GetHSteamPipe = (delegate* unmanaged< int >)E( "SteamAPI_GetHSteamPipe" );
		SteamGameServer_GetHSteamPipe = (delegate* unmanaged< int >)E( "SteamGameServer_GetHSteamPipe" );
		SteamInternal_GameServer_Init_V2 = (delegate* unmanaged< uint, ushort, ushort, int, byte*, byte*, byte*, int >)E( "SteamInternal_GameServer_Init_V2" );
		SteamGameServer_Shutdown = (delegate* unmanaged< void >)E( "SteamGameServer_Shutdown" );
		SteamAPI_ManualDispatch_Init = (delegate* unmanaged< void >)E( "SteamAPI_ManualDispatch_Init" );
		SteamAPI_ManualDispatch_RunFrame = (delegate* unmanaged< int, void >)E( "SteamAPI_ManualDispatch_RunFrame" );
		SteamAPI_ManualDispatch_GetNextCallback = (delegate* unmanaged< int, CallbackMsg*, byte >)E( "SteamAPI_ManualDispatch_GetNextCallback" );
		SteamAPI_ManualDispatch_FreeLastCallback = (delegate* unmanaged< int, void >)E( "SteamAPI_ManualDispatch_FreeLastCallback" );
		SteamAPI_ManualDispatch_GetAPICallResult = (delegate* unmanaged< int, ulong, void*, int, int, byte*, byte >)E( "SteamAPI_ManualDispatch_GetAPICallResult" );

		SteamUser = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamUser_v023" );
		SteamFriends = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamFriends_v018" );
		SteamUtils = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamUtils_v011" );
		SteamGameServerUtils = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamGameServerUtils_v011" );
		SteamApps = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamApps_v009" );
		SteamMatchmaking = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamMatchmaking_v009" );
		SteamMatchmakingServers = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamMatchmakingServers_v003" );
		SteamGameServer = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamGameServer_v015" );
		SteamNetworkingSockets = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamNetworkingSockets_SteamAPI_v013" );
		SteamGameServerNetworkingSockets = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamGameServerNetworkingSockets_SteamAPI_v013" );
		SteamNetworkingUtils = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamNetworkingUtils_SteamAPI_v004" );
		SteamNetworkingMessages = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamNetworkingMessages_SteamAPI_v002" );
		SteamGameServerNetworkingMessages = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamGameServerNetworkingMessages_SteamAPI_v002" );
		SteamInventory = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamInventory_v003" );
		SteamGameServerInventory = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamGameServerInventory_v003" );
		SteamScreenshots = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamScreenshots_v003" );
		SteamGameServerUGC = (delegate* unmanaged< IntPtr >)E( "SteamAPI_SteamGameServerUGC_v021" );

		User_BLoggedOn = (delegate* unmanaged< IntPtr, byte >)E( "SteamAPI_ISteamUser_BLoggedOn" );
		User_GetSteamID = (delegate* unmanaged< IntPtr, ulong >)E( "SteamAPI_ISteamUser_GetSteamID" );
		User_GetAuthSessionTicket = (delegate* unmanaged< IntPtr, void*, int, uint*, SteamNetworkingIdentity*, uint >)E( "SteamAPI_ISteamUser_GetAuthSessionTicket" );
		User_BeginAuthSession = (delegate* unmanaged< IntPtr, void*, int, ulong, int >)E( "SteamAPI_ISteamUser_BeginAuthSession" );
		User_EndAuthSession = (delegate* unmanaged< IntPtr, ulong, void >)E( "SteamAPI_ISteamUser_EndAuthSession" );
		User_CancelAuthTicket = (delegate* unmanaged< IntPtr, uint, void >)E( "SteamAPI_ISteamUser_CancelAuthTicket" );

		Friends_GetPersonaName = (delegate* unmanaged< IntPtr, byte* >)E( "SteamAPI_ISteamFriends_GetPersonaName" );
		Friends_GetFriendCount = (delegate* unmanaged< IntPtr, int, int >)E( "SteamAPI_ISteamFriends_GetFriendCount" );
		Friends_GetFriendByIndex = (delegate* unmanaged< IntPtr, int, int, ulong >)E( "SteamAPI_ISteamFriends_GetFriendByIndex" );
		Friends_GetFriendRelationship = (delegate* unmanaged< IntPtr, ulong, int >)E( "SteamAPI_ISteamFriends_GetFriendRelationship" );
		Friends_GetFriendPersonaState = (delegate* unmanaged< IntPtr, ulong, int >)E( "SteamAPI_ISteamFriends_GetFriendPersonaState" );
		Friends_GetFriendPersonaName = (delegate* unmanaged< IntPtr, ulong, byte* >)E( "SteamAPI_ISteamFriends_GetFriendPersonaName" );
		Friends_GetFriendGamePlayed = (delegate* unmanaged< IntPtr, ulong, void*, byte >)E( "SteamAPI_ISteamFriends_GetFriendGamePlayed" );
		Friends_GetPlayerNickname = (delegate* unmanaged< IntPtr, ulong, byte* >)E( "SteamAPI_ISteamFriends_GetPlayerNickname" );
		Friends_ActivateGameOverlayToUser = (delegate* unmanaged< IntPtr, byte*, ulong, void >)E( "SteamAPI_ISteamFriends_ActivateGameOverlayToUser" );
		Friends_ActivateGameOverlayToWebPage = (delegate* unmanaged< IntPtr, byte*, int, void >)E( "SteamAPI_ISteamFriends_ActivateGameOverlayToWebPage" );
		Friends_ActivateGameOverlayInviteDialog = (delegate* unmanaged< IntPtr, ulong, void >)E( "SteamAPI_ISteamFriends_ActivateGameOverlayInviteDialog" );
		Friends_GetSmallFriendAvatar = (delegate* unmanaged< IntPtr, ulong, int >)E( "SteamAPI_ISteamFriends_GetSmallFriendAvatar" );
		Friends_GetMediumFriendAvatar = (delegate* unmanaged< IntPtr, ulong, int >)E( "SteamAPI_ISteamFriends_GetMediumFriendAvatar" );
		Friends_GetLargeFriendAvatar = (delegate* unmanaged< IntPtr, ulong, int >)E( "SteamAPI_ISteamFriends_GetLargeFriendAvatar" );
		Friends_RequestUserInformation = (delegate* unmanaged< IntPtr, ulong, byte, byte >)E( "SteamAPI_ISteamFriends_RequestUserInformation" );
		Friends_SetRichPresence = (delegate* unmanaged< IntPtr, byte*, byte*, byte >)E( "SteamAPI_ISteamFriends_SetRichPresence" );
		Friends_ClearRichPresence = (delegate* unmanaged< IntPtr, void >)E( "SteamAPI_ISteamFriends_ClearRichPresence" );
		Friends_GetFriendRichPresence = (delegate* unmanaged< IntPtr, ulong, byte*, byte* >)E( "SteamAPI_ISteamFriends_GetFriendRichPresence" );
		Friends_InviteUserToGame = (delegate* unmanaged< IntPtr, ulong, byte*, byte >)E( "SteamAPI_ISteamFriends_InviteUserToGame" );
		Friends_RequestEquippedProfileItems = (delegate* unmanaged< IntPtr, ulong, ulong >)E( "SteamAPI_ISteamFriends_RequestEquippedProfileItems" );
		Friends_GetProfileItemPropertyString = (delegate* unmanaged< IntPtr, ulong, int, int, byte* >)E( "SteamAPI_ISteamFriends_GetProfileItemPropertyString" );

		Utils_GetImageSize = (delegate* unmanaged< IntPtr, int, uint*, uint*, byte >)E( "SteamAPI_ISteamUtils_GetImageSize" );
		Utils_GetImageRGBA = (delegate* unmanaged< IntPtr, int, byte*, int, byte >)E( "SteamAPI_ISteamUtils_GetImageRGBA" );
		Utils_GetAppID = (delegate* unmanaged< IntPtr, uint >)E( "SteamAPI_ISteamUtils_GetAppID" );
		Utils_IsOverlayEnabled = (delegate* unmanaged< IntPtr, byte >)E( "SteamAPI_ISteamUtils_IsOverlayEnabled" );
		Utils_IsRunningOnSteamHardware = (delegate* unmanaged< IntPtr, int >)E( "SteamAPI_ISteamUtils_IsRunningOnSteamHardware" );
		Utils_InitFilterText = (delegate* unmanaged< IntPtr, uint, byte >)E( "SteamAPI_ISteamUtils_InitFilterText" );
		Utils_FilterText = (delegate* unmanaged< IntPtr, int, ulong, byte*, byte*, uint, int >)E( "SteamAPI_ISteamUtils_FilterText" );

		Apps_BIsSubscribedApp = (delegate* unmanaged< IntPtr, uint, byte >)E( "SteamAPI_ISteamApps_BIsSubscribedApp" );
		Apps_BIsDlcInstalled = (delegate* unmanaged< IntPtr, uint, byte >)E( "SteamAPI_ISteamApps_BIsDlcInstalled" );
		Apps_GetAppInstallDir = (delegate* unmanaged< IntPtr, uint, byte*, uint, uint >)E( "SteamAPI_ISteamApps_GetAppInstallDir" );
		Apps_BIsAppInstalled = (delegate* unmanaged< IntPtr, uint, byte >)E( "SteamAPI_ISteamApps_BIsAppInstalled" );
		Apps_GetLaunchCommandLine = (delegate* unmanaged< IntPtr, byte*, int, int >)E( "SteamAPI_ISteamApps_GetLaunchCommandLine" );

		Mm_RequestLobbyList = (delegate* unmanaged< IntPtr, ulong >)E( "SteamAPI_ISteamMatchmaking_RequestLobbyList" );
		Mm_AddRequestLobbyListStringFilter = (delegate* unmanaged< IntPtr, byte*, byte*, int, void >)E( "SteamAPI_ISteamMatchmaking_AddRequestLobbyListStringFilter" );
		Mm_AddRequestLobbyListFilterSlotsAvailable = (delegate* unmanaged< IntPtr, int, void >)E( "SteamAPI_ISteamMatchmaking_AddRequestLobbyListFilterSlotsAvailable" );
		Mm_AddRequestLobbyListDistanceFilter = (delegate* unmanaged< IntPtr, int, void >)E( "SteamAPI_ISteamMatchmaking_AddRequestLobbyListDistanceFilter" );
		Mm_AddRequestLobbyListResultCountFilter = (delegate* unmanaged< IntPtr, int, void >)E( "SteamAPI_ISteamMatchmaking_AddRequestLobbyListResultCountFilter" );
		Mm_GetLobbyByIndex = (delegate* unmanaged< IntPtr, int, ulong >)E( "SteamAPI_ISteamMatchmaking_GetLobbyByIndex" );
		Mm_CreateLobby = (delegate* unmanaged< IntPtr, int, int, ulong >)E( "SteamAPI_ISteamMatchmaking_CreateLobby" );
		Mm_JoinLobby = (delegate* unmanaged< IntPtr, ulong, ulong >)E( "SteamAPI_ISteamMatchmaking_JoinLobby" );
		Mm_LeaveLobby = (delegate* unmanaged< IntPtr, ulong, void >)E( "SteamAPI_ISteamMatchmaking_LeaveLobby" );
		Mm_InviteUserToLobby = (delegate* unmanaged< IntPtr, ulong, ulong, byte >)E( "SteamAPI_ISteamMatchmaking_InviteUserToLobby" );
		Mm_GetNumLobbyMembers = (delegate* unmanaged< IntPtr, ulong, int >)E( "SteamAPI_ISteamMatchmaking_GetNumLobbyMembers" );
		Mm_GetLobbyMemberByIndex = (delegate* unmanaged< IntPtr, ulong, int, ulong >)E( "SteamAPI_ISteamMatchmaking_GetLobbyMemberByIndex" );
		Mm_GetLobbyData = (delegate* unmanaged< IntPtr, ulong, byte*, byte* >)E( "SteamAPI_ISteamMatchmaking_GetLobbyData" );
		Mm_SetLobbyData = (delegate* unmanaged< IntPtr, ulong, byte*, byte*, byte >)E( "SteamAPI_ISteamMatchmaking_SetLobbyData" );
		Mm_GetLobbyDataCount = (delegate* unmanaged< IntPtr, ulong, int >)E( "SteamAPI_ISteamMatchmaking_GetLobbyDataCount" );
		Mm_GetLobbyDataByIndex = (delegate* unmanaged< IntPtr, ulong, int, byte*, int, byte*, int, byte >)E( "SteamAPI_ISteamMatchmaking_GetLobbyDataByIndex" );
		Mm_DeleteLobbyData = (delegate* unmanaged< IntPtr, ulong, byte*, byte >)E( "SteamAPI_ISteamMatchmaking_DeleteLobbyData" );
		Mm_GetLobbyMemberData = (delegate* unmanaged< IntPtr, ulong, ulong, byte*, byte* >)E( "SteamAPI_ISteamMatchmaking_GetLobbyMemberData" );
		Mm_SetLobbyMemberData = (delegate* unmanaged< IntPtr, ulong, byte*, byte*, void >)E( "SteamAPI_ISteamMatchmaking_SetLobbyMemberData" );
		Mm_SendLobbyChatMsg = (delegate* unmanaged< IntPtr, ulong, void*, int, byte >)E( "SteamAPI_ISteamMatchmaking_SendLobbyChatMsg" );
		Mm_GetLobbyChatEntry = (delegate* unmanaged< IntPtr, ulong, int, ulong*, void*, int, int*, int >)E( "SteamAPI_ISteamMatchmaking_GetLobbyChatEntry" );
		Mm_RequestLobbyData = (delegate* unmanaged< IntPtr, ulong, byte >)E( "SteamAPI_ISteamMatchmaking_RequestLobbyData" );
		Mm_SetLobbyMemberLimit = (delegate* unmanaged< IntPtr, ulong, int, byte >)E( "SteamAPI_ISteamMatchmaking_SetLobbyMemberLimit" );
		Mm_GetLobbyMemberLimit = (delegate* unmanaged< IntPtr, ulong, int >)E( "SteamAPI_ISteamMatchmaking_GetLobbyMemberLimit" );
		Mm_SetLobbyType = (delegate* unmanaged< IntPtr, ulong, int, byte >)E( "SteamAPI_ISteamMatchmaking_SetLobbyType" );
		Mm_GetLobbyOwner = (delegate* unmanaged< IntPtr, ulong, ulong >)E( "SteamAPI_ISteamMatchmaking_GetLobbyOwner" );
		Mm_SetLobbyOwner = (delegate* unmanaged< IntPtr, ulong, ulong, byte >)E( "SteamAPI_ISteamMatchmaking_SetLobbyOwner" );

		Mms_RequestInternetServerList = (delegate* unmanaged< IntPtr, uint, MatchMakingKeyValuePair**, uint, IntPtr, IntPtr >)E( "SteamAPI_ISteamMatchmakingServers_RequestInternetServerList" );
		Mms_RequestLANServerList = (delegate* unmanaged< IntPtr, uint, IntPtr, IntPtr >)E( "SteamAPI_ISteamMatchmakingServers_RequestLANServerList" );
		Mms_ReleaseRequest = (delegate* unmanaged< IntPtr, IntPtr, void >)E( "SteamAPI_ISteamMatchmakingServers_ReleaseRequest" );
		Mms_GetServerDetails = (delegate* unmanaged< IntPtr, IntPtr, int, byte* >)E( "SteamAPI_ISteamMatchmakingServers_GetServerDetails" );

		Gs_SetProduct = (delegate* unmanaged< IntPtr, byte*, void >)E( "SteamAPI_ISteamGameServer_SetProduct" );
		Gs_SetGameDescription = (delegate* unmanaged< IntPtr, byte*, void >)E( "SteamAPI_ISteamGameServer_SetGameDescription" );
		Gs_SetModDir = (delegate* unmanaged< IntPtr, byte*, void >)E( "SteamAPI_ISteamGameServer_SetModDir" );
		Gs_SetDedicatedServer = (delegate* unmanaged< IntPtr, byte, void >)E( "SteamAPI_ISteamGameServer_SetDedicatedServer" );
		Gs_LogOn = (delegate* unmanaged< IntPtr, byte*, void >)E( "SteamAPI_ISteamGameServer_LogOn" );
		Gs_LogOnAnonymous = (delegate* unmanaged< IntPtr, void >)E( "SteamAPI_ISteamGameServer_LogOnAnonymous" );
		Gs_LogOff = (delegate* unmanaged< IntPtr, void >)E( "SteamAPI_ISteamGameServer_LogOff" );
		Gs_BLoggedOn = (delegate* unmanaged< IntPtr, byte >)E( "SteamAPI_ISteamGameServer_BLoggedOn" );
		Gs_GetSteamID = (delegate* unmanaged< IntPtr, ulong >)E( "SteamAPI_ISteamGameServer_GetSteamID" );
		Gs_SetMaxPlayerCount = (delegate* unmanaged< IntPtr, int, void >)E( "SteamAPI_ISteamGameServer_SetMaxPlayerCount" );
		Gs_SetBotPlayerCount = (delegate* unmanaged< IntPtr, int, void >)E( "SteamAPI_ISteamGameServer_SetBotPlayerCount" );
		Gs_SetServerName = (delegate* unmanaged< IntPtr, byte*, void >)E( "SteamAPI_ISteamGameServer_SetServerName" );
		Gs_SetMapName = (delegate* unmanaged< IntPtr, byte*, void >)E( "SteamAPI_ISteamGameServer_SetMapName" );
		Gs_SetPasswordProtected = (delegate* unmanaged< IntPtr, byte, void >)E( "SteamAPI_ISteamGameServer_SetPasswordProtected" );
		Gs_SetGameTags = (delegate* unmanaged< IntPtr, byte*, void >)E( "SteamAPI_ISteamGameServer_SetGameTags" );
		Gs_SetAdvertiseServerActive = (delegate* unmanaged< IntPtr, byte, void >)E( "SteamAPI_ISteamGameServer_SetAdvertiseServerActive" );
		Gs_BeginAuthSession = (delegate* unmanaged< IntPtr, void*, int, ulong, int >)E( "SteamAPI_ISteamGameServer_BeginAuthSession" );
		Gs_EndAuthSession = (delegate* unmanaged< IntPtr, ulong, void >)E( "SteamAPI_ISteamGameServer_EndAuthSession" );
		Gs_GetPublicIP = (delegate* unmanaged< IntPtr, SteamIPAddress >)E( "SteamAPI_ISteamGameServer_GetPublicIP" );

		Ns_CreateListenSocketIP = (delegate* unmanaged< IntPtr, SteamNetworkingIPAddr*, int, void*, uint >)E( "SteamAPI_ISteamNetworkingSockets_CreateListenSocketIP" );
		Ns_ConnectByIPAddress = (delegate* unmanaged< IntPtr, SteamNetworkingIPAddr*, int, void*, uint >)E( "SteamAPI_ISteamNetworkingSockets_ConnectByIPAddress" );
		Ns_CreateListenSocketP2P = (delegate* unmanaged< IntPtr, int, int, void*, uint >)E( "SteamAPI_ISteamNetworkingSockets_CreateListenSocketP2P" );
		Ns_ConnectP2P = (delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, int, int, void*, uint >)E( "SteamAPI_ISteamNetworkingSockets_ConnectP2P" );
		Ns_AcceptConnection = (delegate* unmanaged< IntPtr, uint, int >)E( "SteamAPI_ISteamNetworkingSockets_AcceptConnection" );
		Ns_CloseConnection = (delegate* unmanaged< IntPtr, uint, int, byte*, byte, byte >)E( "SteamAPI_ISteamNetworkingSockets_CloseConnection" );
		Ns_CloseListenSocket = (delegate* unmanaged< IntPtr, uint, byte >)E( "SteamAPI_ISteamNetworkingSockets_CloseListenSocket" );
		Ns_SendMessages = (delegate* unmanaged< IntPtr, int, IntPtr*, long*, byte, void >)E( "SteamAPI_ISteamNetworkingSockets_SendMessages" );
		Ns_ReceiveMessagesOnConnection = (delegate* unmanaged< IntPtr, uint, IntPtr*, int, int >)E( "SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnConnection" );
		Ns_GetConnectionInfo = (delegate* unmanaged< IntPtr, uint, byte*, byte >)E( "SteamAPI_ISteamNetworkingSockets_GetConnectionInfo" );
		Ns_GetConnectionRealTimeStatus = (delegate* unmanaged< IntPtr, uint, SteamNetConnectionRealTimeStatus*, int, void*, int >)E( "SteamAPI_ISteamNetworkingSockets_GetConnectionRealTimeStatus" );
		Ns_GetListenSocketAddress = (delegate* unmanaged< IntPtr, uint, SteamNetworkingIPAddr*, byte >)E( "SteamAPI_ISteamNetworkingSockets_GetListenSocketAddress" );
		Ns_GetIdentity = (delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, byte >)E( "SteamAPI_ISteamNetworkingSockets_GetIdentity" );
		Ns_InitAuthentication = (delegate* unmanaged< IntPtr, int >)E( "SteamAPI_ISteamNetworkingSockets_InitAuthentication" );
		Ns_CreatePollGroup = (delegate* unmanaged< IntPtr, uint >)E( "SteamAPI_ISteamNetworkingSockets_CreatePollGroup" );
		Ns_DestroyPollGroup = (delegate* unmanaged< IntPtr, uint, byte >)E( "SteamAPI_ISteamNetworkingSockets_DestroyPollGroup" );
		Ns_SetConnectionPollGroup = (delegate* unmanaged< IntPtr, uint, uint, byte >)E( "SteamAPI_ISteamNetworkingSockets_SetConnectionPollGroup" );
		Ns_ReceiveMessagesOnPollGroup = (delegate* unmanaged< IntPtr, uint, IntPtr*, int, int >)E( "SteamAPI_ISteamNetworkingSockets_ReceiveMessagesOnPollGroup" );
		Ns_BeginAsyncRequestFakeIP = (delegate* unmanaged< IntPtr, int, byte >)E( "SteamAPI_ISteamNetworkingSockets_BeginAsyncRequestFakeIP" );
		Ns_CreateListenSocketP2PFakeIP = (delegate* unmanaged< IntPtr, int, int, void*, uint >)E( "SteamAPI_ISteamNetworkingSockets_CreateListenSocketP2PFakeIP" );

		Nu_AllocateMessage = (delegate* unmanaged< IntPtr, int, SteamNetworkingMessage* >)E( "SteamAPI_ISteamNetworkingUtils_AllocateMessage" );
		Nu_InitRelayNetworkAccess = (delegate* unmanaged< IntPtr, void >)E( "SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess" );
		Nu_GetRelayNetworkStatus = (delegate* unmanaged< IntPtr, byte*, int >)E( "SteamAPI_ISteamNetworkingUtils_GetRelayNetworkStatus" );
		Nu_GetLocalPingLocation = (delegate* unmanaged< IntPtr, byte*, float >)E( "SteamAPI_ISteamNetworkingUtils_GetLocalPingLocation" );
		Nu_EstimatePingTimeFromLocalHost = (delegate* unmanaged< IntPtr, byte*, int >)E( "SteamAPI_ISteamNetworkingUtils_EstimatePingTimeFromLocalHost" );
		Nu_ConvertPingLocationToString = (delegate* unmanaged< IntPtr, byte*, byte*, int, void >)E( "SteamAPI_ISteamNetworkingUtils_ConvertPingLocationToString" );
		Nu_ParsePingLocationString = (delegate* unmanaged< IntPtr, byte*, byte*, byte >)E( "SteamAPI_ISteamNetworkingUtils_ParsePingLocationString" );
		Nu_SetDebugOutputFunction = (delegate* unmanaged< IntPtr, int, delegate* unmanaged< int, byte*, void >, void >)E( "SteamAPI_ISteamNetworkingUtils_SetDebugOutputFunction" );
		Nu_SetGlobalConfigValueInt32 = (delegate* unmanaged< IntPtr, int, int, byte >)E( "SteamAPI_ISteamNetworkingUtils_SetGlobalConfigValueInt32" );
		Nu_SetGlobalConfigValueFloat = (delegate* unmanaged< IntPtr, int, float, byte >)E( "SteamAPI_ISteamNetworkingUtils_SetGlobalConfigValueFloat" );
		IPAddr_ToString = (delegate* unmanaged< SteamNetworkingIPAddr*, byte*, uint, byte, void >)E( "SteamAPI_SteamNetworkingIPAddr_ToString" );
		IPAddr_ParseString = (delegate* unmanaged< SteamNetworkingIPAddr*, byte*, byte >)E( "SteamAPI_SteamNetworkingIPAddr_ParseString" );
		Identity_ToString = (delegate* unmanaged< SteamNetworkingIdentity*, byte*, uint, void >)E( "SteamAPI_SteamNetworkingIdentity_ToString" );
		Message_Release = (delegate* unmanaged< SteamNetworkingMessage*, void >)E( "SteamAPI_SteamNetworkingMessage_t_Release" );

		Nm_SendMessageToUser = (delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, void*, uint, int, int, int >)E( "SteamAPI_ISteamNetworkingMessages_SendMessageToUser" );
		Nm_ReceiveMessagesOnChannel = (delegate* unmanaged< IntPtr, int, IntPtr*, int, int >)E( "SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel" );
		Nm_AcceptSessionWithUser = (delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, byte >)E( "SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser" );
		Nm_CloseChannelWithUser = (delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, int, byte >)E( "SteamAPI_ISteamNetworkingMessages_CloseChannelWithUser" );
		Nm_CloseSessionWithUser = (delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, byte >)E( "SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser" );
		Nm_GetSessionConnectionInfo = (delegate* unmanaged< IntPtr, SteamNetworkingIdentity*, byte*, SteamNetConnectionRealTimeStatus*, int >)E( "SteamAPI_ISteamNetworkingMessages_GetSessionConnectionInfo" );

		Inv_GetResultStatus = (delegate* unmanaged< IntPtr, int, int >)E( "SteamAPI_ISteamInventory_GetResultStatus" );
		Inv_GetResultItems = (delegate* unmanaged< IntPtr, int, SteamItemDetails*, uint*, byte >)E( "SteamAPI_ISteamInventory_GetResultItems" );
		Inv_GetResultItemProperty = (delegate* unmanaged< IntPtr, int, uint, byte*, byte*, uint*, byte >)E( "SteamAPI_ISteamInventory_GetResultItemProperty" );
		Inv_DestroyResult = (delegate* unmanaged< IntPtr, int, void >)E( "SteamAPI_ISteamInventory_DestroyResult" );
		Inv_GetAllItems = (delegate* unmanaged< IntPtr, int*, byte >)E( "SteamAPI_ISteamInventory_GetAllItems" );
		Inv_SerializeResult = (delegate* unmanaged< IntPtr, int, void*, uint*, byte >)E( "SteamAPI_ISteamInventory_SerializeResult" );
		Inv_DeserializeResult = (delegate* unmanaged< IntPtr, int*, void*, uint, byte, byte >)E( "SteamAPI_ISteamInventory_DeserializeResult" );
		Inv_LoadItemDefinitions = (delegate* unmanaged< IntPtr, byte >)E( "SteamAPI_ISteamInventory_LoadItemDefinitions" );
		Inv_GetItemDefinitionIDs = (delegate* unmanaged< IntPtr, int*, uint*, byte >)E( "SteamAPI_ISteamInventory_GetItemDefinitionIDs" );
		Inv_GetItemDefinitionProperty = (delegate* unmanaged< IntPtr, int, byte*, byte*, uint*, byte >)E( "SteamAPI_ISteamInventory_GetItemDefinitionProperty" );

		Screenshots_WriteScreenshot = (delegate* unmanaged< IntPtr, void*, uint, int, int, uint >)E( "SteamAPI_ISteamScreenshots_WriteScreenshot" );
		Ugc_BInitWorkshopForGameServer = (delegate* unmanaged< IntPtr, uint, byte*, byte >)E( "SteamAPI_ISteamUGC_BInitWorkshopForGameServer" );

		return missing;
	}
}
