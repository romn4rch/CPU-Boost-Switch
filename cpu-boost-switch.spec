# -*- mode: python ; coding: utf-8 -*-

import os

a = Analysis(
    [os.path.join(SPECPATH, "app", "main.py")],
    pathex=[SPECPATH],
    binaries=[],
    datas=[
        (os.path.join(SPECPATH, "assets", "cpu-boost-switch.ico"), "assets"),
        (os.path.join(SPECPATH, "app", "ui", "theme.qss"), os.path.join("app", "ui")),
    ],
    hiddenimports=[],
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=[],
    noarchive=False,
    optimize=0,
)
pyz = PYZ(a.pure)
exe = EXE(
    pyz,
    a.scripts,
    a.binaries,
    a.datas,
    [],
    name="CPU-Boost-Switch",
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=True,
    console=False,
    disable_windowed_traceback=False,
    argv_emulation=False,
    target_arch=None,
    codesign_identity=None,
    entitlements_file=None,
    icon=os.path.join(SPECPATH, "assets", "cpu-boost-switch.ico"),
    manifest=os.path.join(SPECPATH, "app", "app.manifest"),
    uac_admin=False,
)
