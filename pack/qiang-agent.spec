# PyInstaller 打包配置：把 agent\ 冻结成 tools\agent\qiang-agent.exe（onedir，免 Python 环境）。
# -*- mode: python ; coding: utf-8 -*-
import pathlib

AGENT_DIR = pathlib.Path(SPECPATH).parent / 'agent'

from PyInstaller.utils.hooks import collect_data_files, collect_submodules

hidden = []
# uvicorn 按字符串动态导入协议/生命周期实现，冻结后必须显式收进来
hidden += collect_submodules('uvicorn')
hidden += collect_submodules('rapidocr_onnxruntime')
# pdf2docx 按模块名字符串动态取 fitz；fontTools 被 PyMuPDF 间接用到
hidden += collect_submodules('pdf2docx')
hidden += collect_submodules('fitz')
# playwright 的 async_api 是在函数里 import 的，且 driver 靠子进程起 node，
# greenlet/pyee 只被 _impl 内部引用——冻结探针容易漏，显式收。
hidden += collect_submodules('playwright')
hidden += ['greenlet', 'pyee']
# 新 PDF→Word 快路径在函数内延迟 import python-docx，静态分析扫不到，显式收进来
hidden += ['docx', 'docx.shared', 'docx.oxml', 'docx.oxml.ns', 'docx.image']
hidden += ['numpy']
datas = collect_data_files('rapidocr_onnxruntime')  # 检测/方向/识别三个 onnx 模型 + 默认配置
datas += collect_data_files('onnxruntime')
datas += collect_data_files('pymupdf')  # MuPDF 的 dll 与自带字体，缺了 PDF→Word 会在运行时炸
# AI 浏览器：只收 node driver（driver/node.exe + package，约 106MB）。
# 浏览器本体不进包——launch 时走 channel=msedge/chrome 用系统里已有的 Edge，
# 那 150MB 的 ms-playwright Chromium 是境内基本下不动的东西，收进来只会让装机验收卡在下载上。
datas += collect_data_files('playwright')

a = Analysis(
    [str(AGENT_DIR / 'server.py')],
    pathex=[str(AGENT_DIR)],
    binaries=[],
    datas=datas,
    hiddenimports=hidden,
    hookspath=[],
    # 语音转文字已下线：显式挡掉 faster_whisper 及其推理依赖，避免装机的旧 agent 环境把百 MB 语音引擎带回包里
    excludes=['torch', 'matplotlib', 'PyQt5', 'tkinter',
              'faster_whisper', 'ctranslate2', 'av'],
    noarchive=False,
)
pyz = PYZ(a.pure)

exe = EXE(
    pyz,
    a.scripts,
    exclude_binaries=True,
    name='qiang-agent',
    debug=False,
    console=True,  # 由 C# 端 CreateNoWindow 拉起，不会闪出黑窗；关掉 console 会让 logging 拿到 None stdout
    strip=None,
    upx=False,
)
coll = COLLECT(exe, a.binaries, a.datas, strip=None, upx=False, name='qiang-agent')
