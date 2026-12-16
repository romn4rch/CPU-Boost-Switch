"""Design tokens and stylesheet loader for the dark macOS-inspired theme.

QSS has no native variables, so ``theme.qss`` is a small ``str.format``
template: colors, radii, and spacing live here in one place and are
substituted into the template at load time. This keeps every value the
reference design specifies (canvas/panel colors, accent blue, radii) easy to
tweak without hunting through literal hex codes scattered across a stylesheet.
"""

from __future__ import annotations

from app.utils.resources import resource_path

TOKENS: dict[str, str] = {
    # Canvas / surfaces
    "canvas": "#0E1013",
    "canvas_alt": "#14171B",
    "panel": "#1A1E24",
    "panel_alt": "#20242B",
    "panel_hover": "#242831",
    "border": "#2A2F38",
    "border_subtle": "#22262E",
    # Typography
    "text_primary": "#F2F4F7",
    "text_secondary": "#9AA3AF",
    "text_muted": "#6B7280",
    # Accent / state colors
    "accent": "#0A84FF",
    "accent_hover": "#2E97FF",
    "accent_pressed": "#0668CC",
    "success": "#30D158",
    "warning": "#FFD60A",
    "danger": "#FF453A",
    "amber": "#FF9F0A",
    "teal": "#40C8B4",
    # Metrics
    "radius_lg": "14px",
    "radius_md": "10px",
    "radius_sm": "6px",
    "radius_pill": "999px",
    "spacing_sm": "8px",
    "spacing_md": "14px",
    "spacing_lg": "20px",
}


def load_stylesheet() -> str:
    """Load ``theme.qss`` and substitute the design tokens into it."""
    template = resource_path("app/ui/theme.qss").read_text(encoding="utf-8")
    return template.format(**TOKENS)
