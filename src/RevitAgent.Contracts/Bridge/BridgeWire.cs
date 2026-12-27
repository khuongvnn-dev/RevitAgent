namespace RevitAgent.Contracts.Bridge
{
    /// <summary>
    /// Constants shared by the Host (gateway) and the in-Revit Bridge add-in.
    /// Pure BCL: this file is compiled into Contracts AND linked as source into the Bridge, which must
    /// not reference Contracts or System.Text.Json (Revit loads many add-ins; private copies of common
    /// libraries conflict). Keep it free of dependencies.
    /// </summary>
    public static class BridgeWire
    {
        /// <summary>Wire protocol version reported by <c>ping</c>. Bump on breaking changes.</summary>
        public const int ProtocolVersion = 1;

        /// <summary>Stable AddInId of the v2 Bridge (manifest + CodeSigning trust value name, lowercased).</summary>
        public const string AddInId = "2B0C5AC5-295C-415B-BAAD-F731A61C66D8";

        /// <summary>AddInId of the retired v1 Bridge manifest (removed by the installer when found).</summary>
        public const string LegacyAddInId = "B62FE48B-C998-4B81-912A-18A811440C92";

        public const string VendorId = "RVAG";

        public const string AddInName = "RevitAgent Bridge";

        public const string ManifestFileName = "RevitAgent.Bridge.addin";

        public const string AssemblyFileName = "RevitAgent.Bridge.dll";

        public const string FullClassName = "RevitAgent.Bridge.BridgeApplication";

        /// <summary>Default execution budget when a request carries <c>timeout_sec</c> = 0.</summary>
        public const int DefaultTimeoutSec = 60;

        /// <summary>Upper bound for <c>timeout_sec</c>.</summary>
        public const int MaxTimeoutSec = 3600;

        /// <summary>Largest accepted frame payload (bytes).</summary>
        public const int MaxPayloadBytes = 32 * 1024 * 1024;
    }

    /// <summary>
    /// Tool names understood by the Bridge. The Host-side gateway tools with the same names forward to it
    /// (see RevitAgent.Core.Bridge.BridgeToolCatalog). <see cref="Ping"/> (bridge_status uses it), <see cref="Cancel"/>, <see cref="FamilyRead"/>
    /// (the family tools use it), <see cref="DocNew"/> (one part of the gateway tool of that name) and <see cref="WindowTree"/> (ui_snapshot and the
    /// searches of the ui_* tools use it) are internal.
    /// </summary>
    public static class BridgeToolNames
    {
        public const string Ping = "ping";

        /// <summary>
        /// Takes the request with the <c>id</c> back that Revit has not begun with: <c>{cancelled, started}</c>. Answered by the server itself, so
        /// the gateway knows for sure whether a call ran whose rights the owner took back while it waited.
        /// </summary>
        public const string Cancel = "cancel";
        public const string DocInfo = "doc_info";
        public const string DocListOpen = "doc_list_open";
        public const string DocOpen = "doc_open";
        public const string DocNew = "doc_new";
        public const string DocClose = "doc_close";
        public const string DocSave = "doc_save";
        public const string DocExport = "doc_export";
        public const string ModelListCategories = "model_list_categories";
        public const string ModelQueryElements = "model_query_elements";
        public const string ModelGetElement = "model_get_element";
        public const string ModelListViews = "model_list_views";
        public const string ModelGetWarnings = "model_get_warnings";
        public const string ModelSetValues = "model_set_values";
        public const string ModelCreateElements = "model_create_elements";
        public const string ModelTransformElements = "model_transform_elements";
        public const string ModelCheck = "model_check";
        public const string ProjectSetPosition = "project_set_position";
        public const string ScheduleListSchedulableCategories = "schedule_list_schedulable_categories";
        public const string ScheduleRead = "schedule_read";
        public const string ScheduleCreate = "schedule_create";
        public const string RibbonListItems = "ribbon_list_items";
        public const string CommandListPostable = "command_list_postable";
        public const string CommandPost = "command_post";
        public const string ViewActivate = "view_activate";
        public const string ViewExportImage = "view_export_image";
        public const string ViewChange = "view_change";
        public const string SelectionGet = "selection_get";
        public const string SelectionSet = "selection_set";
        public const string DialogListEvents = "dialog_list_events";
        public const string FamilyRead = "family_read";

        /// <summary>The elements of Revit's main window (<see cref="WindowTreeWire"/>).</summary>
        public const string WindowTree = "window_tree";

        /// <summary>Every forwarded tool (excludes <see cref="Ping"/>, <see cref="Cancel"/>, <see cref="FamilyRead"/>, <see cref="DocNew"/> and <see cref="WindowTree"/>).</summary>
        public static readonly string[] Forwarded =
        {
            DocInfo, DocListOpen, DocOpen, DocClose, DocSave, DocExport,
            ModelListCategories, ModelQueryElements, ModelGetElement, ModelListViews, ModelGetWarnings,
            ModelSetValues, ModelCreateElements, ModelTransformElements, ProjectSetPosition, ModelCheck,
            ScheduleListSchedulableCategories, ScheduleRead, ScheduleCreate,
            RibbonListItems, CommandListPostable, CommandPost,
            ViewActivate, ViewExportImage, ViewChange, SelectionGet, SelectionSet, DialogListEvents,
        };
    }
}
