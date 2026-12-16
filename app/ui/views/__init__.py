"""Per-screen view widgets for the dark macOS-inspired CPU Boost Switch UI.

Each view is a plain ``QWidget`` that only builds layout/widgets and exposes
them as public attributes. All backend wiring (signal connections, settings
persistence, worker jobs) stays in :class:`app.ui.main_window.MainWindow`, so
these views have no dependency on power_controller/telemetry/user_profiles.
"""
