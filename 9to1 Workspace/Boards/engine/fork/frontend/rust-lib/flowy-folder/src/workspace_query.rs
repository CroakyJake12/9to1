// 9to1 modifications to AppFlowy 0.14.11, 31 December 2026. AGPL-3.0.
/// A folder owns the current workspace and its visible views. Account-wide
/// membership comes from the separate user service. Reject a switch mid-read.
pub(crate) fn get_all_workspace_handler<T>(
    requested: (&str, i64),
    current: (&str, i64),
    workspace: T,
    identity: impl Fn(&T) -> &str,
) -> Option<Vec<T>> {
    if requested != current || requested.0.is_empty() || identity(&workspace) != current.0 {
        return None;
    }
    Some(vec![workspace])
}
