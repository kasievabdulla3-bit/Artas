namespace Artas.Execution.Orchestration;

public static class AutonomousPlannerToolNames
{
    public static readonly IReadOnlyList<string> All = Array.AsReadOnly(
    [
        "create_folder", "create_file", "read_text_file", "list_directory", "append_file", "replace_in_file", "copy_path", "move_path", "delete_path", "batch_move_paths", "batch_copy_paths", "batch_delete_paths",
        "create_archive", "extract_archive", "compare_files", "compare_folders",
        "analyze_table", "analyze_project", "summarize_document", "restore_document_backup", "convert_document", "convert_folder_documents",
        "search_files", "search_folders", "search_text_in_files", "find_large_files",
        "open_file", "open_folder", "open_url", "search_web", "fetch_webpage", "extract_webpage_contacts", "search_webpage_text", "search_web_results", "compile_research_report", "compose_email", "mcp_call",
        "launch_app", "rescan_apps", "get_task_history", "run_shell_command", "get_datetime", "wait", "get_system_info", "get_battery_status", "list_processes", "network_status",
        "get_volume", "set_volume", "change_volume", "unmute_volume", "speak_text", "get_clipboard", "set_clipboard", "take_screenshot", "describe_screen",
        "list_windows", "list_window_elements", "focus_window", "close_window", "minimize_active_window", "maximize_active_window", "restore_active_window", "snap_active_window",
        "click_element", "click_cursor", "move_cursor", "scroll_cursor", "drag_cursor", "type_text", "press_keys",
    ]);
}
