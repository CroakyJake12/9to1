// 9to1 modifications to AppFlowy 0.14.11, 31 December 2026. AGPL-3.0.
/// Use the same visible rows as the calendar, in view order. An absent
/// timestamp is distinct from midnight on the epoch or a pre-epoch date.
pub(crate) fn get_no_date_calendar_events_handler<T, R>(
    events: Vec<T>,
    timestamp: impl Fn(&T) -> Option<i64>,
    project: impl FnMut(T) -> R,
) -> Vec<R> {
    events
        .into_iter()
        .filter(|event| timestamp(event).is_none())
        .map(project)
        .collect()
}
