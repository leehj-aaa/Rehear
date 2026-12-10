"""State-level gates for choosing a listener's primary behavior family."""

from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from odi.EVC.schema import AudienceState, Direction, DominantAxis, StateLevel


STATE_LEVEL_BOUNDARY = 0.34
TIE_THRESHOLD = 0.10


def classify_level(value: float) -> 'StateLevel':
    if value <= -STATE_LEVEL_BOUNDARY:
        return 'low'
    if value >= STATE_LEVEL_BOUNDARY:
        return 'high'
    return 'mid'


def choose_dominant_axis(
    state: 'AudienceState', previous: 'DominantAxis | None' = None,
) -> 'tuple[DominantAxis | None, Direction | None]':
    # Middle levels are still used to filter and score clips within a family.
    values = {axis: value for axis, value in (('E', state.E), ('V', state.V), ('C', state.C))
              if classify_level(value) != 'mid'}
    if not values:
        return None, None

    largest = max(map(abs, values.values()))
    tied = {axis for axis, value in values.items() if abs(value) >= largest - TIE_THRESHOLD}
    for axis in ('C', 'V', 'E'):
        if axis in tied and values[axis] < 0:
            return axis, 'negative'
    if previous in tied:
        return previous, 'positive'
    return next(axis for axis in ('E', 'C', 'V') if axis in tied), 'positive'


def level_affinity(level: 'StateLevel', value: float) -> float:
    span = 1.0 - STATE_LEVEL_BOUNDARY
    if level == 'low':
        return max(0.0, min(1.0, (-value - STATE_LEVEL_BOUNDARY) / span))
    if level == 'high':
        return max(0.0, min(1.0, (value - STATE_LEVEL_BOUNDARY) / span))
    return max(0.0, 1.0 - abs(value) / STATE_LEVEL_BOUNDARY)


def install(behavior_engine, reaction_scheduler):
    behavior_engine.classify_level = classify_level
    behavior_engine.choose_dominant_axis = choose_dominant_axis
    behavior_engine.level_affinity = level_affinity
    # The scheduler imports the selector directly for its change detection.
    reaction_scheduler.choose_dominant_axis = choose_dominant_axis
