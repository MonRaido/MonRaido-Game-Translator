#!/usr/bin/env python3
"""
MonRaido Game Translator — Local Offline Translator Bridge (Argos Translate & Opus-MT)

Exposes the exact same local HTTP endpoint format used by NllbLocal in MonRaido:
  GET http://127.0.0.1:7860/api/v4/translator?text=...&source=eng_Latn&target=tur_Latn
  -> {"result": "..."}

Zero Docker required. Runs 100% offline over loopback (127.0.0.1), so even games
blocked by Windows Firewall can translate live in-game via MonRaido's NLLB engine!

Usage:
  python scripts/local_offline_translator_server.py --engine argos
  python scripts/local_offline_translator_server.py --engine opus
"""

import argparse
import glob
import json
import os
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse

LANG_MAP = {
    "eng_latn": "en",
    "tur_latn": "tr",
    "rus_cyrl": "ru",
    "deu_latn": "de",
    "fra_latn": "fr",
    "spa_latn": "es",
    "ita_latn": "it",
    "por_latn": "pt",
    "pol_latn": "pl",
    "nld_latn": "nl",
    "ukr_cyrl": "uk",
    "ces_latn": "cs",
    "jpn_jpan": "ja",
    "kor_hang": "ko",
    "zho_hans": "zh",
    "arb_arab": "ar",
}


def norm_lang(code: str, default: str) -> str:
    if not code:
        return default
    low = code.strip().lower()
    if low == "auto":
        return default
    return LANG_MAP.get(low, low.split("_")[0])


def find_default_cache_dir() -> str:
    script_dir = os.path.dirname(os.path.abspath(__file__))
    candidates = [
        os.path.join(script_dir, "..", "Cache", "OfflineModels"),
        os.path.join(os.getcwd(), "Cache", "OfflineModels"),
        os.path.join(script_dir, "..", "src", "MonRaido.App", "bin", "Debug", "net10.0-windows", "Cache", "OfflineModels"),
    ]
    for path in candidates:
        full = os.path.abspath(path)
        if os.path.isdir(full):
            return full
    return os.path.abspath(candidates[0])


class ArgosEngine:
    def __init__(self, cache_dir: str, model_dir: str | None = None):
        try:
            import argostranslate.package as pkg
            import argostranslate.translate as tr
        except ImportError:
            sys.exit(
                "[HATA] argostranslate kurulu degil.\n"
                "Kurmak icin: pip install argostranslate"
            )

        self._tr = tr
        search_dir = model_dir or os.path.join(cache_dir, "argos")
        local_models = sorted(glob.glob(os.path.join(search_dir, "*.argosmodel")))
        for path in local_models:
            print(f"[Argos] Yerel paket yukleniyor: {path}")
            pkg.install_from_path(path)

        installed = tr.get_installed_languages()
        if not installed:
            print(
                "[UYARI] Kurulu Argos dil paketi bulunamadi.\n"
                f"  - .argosmodel dosyasini suraya atin: {search_dir}\n"
                "  - Veya: argospm update && argospm install translate-en_tr"
            )
        else:
            codes = ", ".join(l.code for l in installed)
            print(f"[Argos] Kurulu diller: {codes}")

        self.name = "argos"
        self.model = os.path.basename(local_models[0]) if local_models else "argospm-installed"

    def translate(self, text: str, src: str, tgt: str) -> str:
        return self._tr.translate(text, src, tgt)


class OpusEngine:
    def __init__(self, cache_dir: str, model_dir: str | None = None, device: str = "cpu"):
        try:
            import torch
            from transformers import AutoModelForSeq2SeqLM, AutoTokenizer
        except ImportError:
            sys.exit(
                "[HATA] transformers / sentencepiece / torch kurulu degil.\n"
                "Kurmak icin: pip install transformers sentencepiece torch"
            )

        local_dir = model_dir or os.path.join(cache_dir, "opus-mt-en-tr")
        has_local = os.path.isfile(os.path.join(local_dir, "config.json")) and (
            os.path.isfile(os.path.join(local_dir, "model.safetensors"))
            or os.path.isfile(os.path.join(local_dir, "pytorch_model.bin"))
        )
        source = local_dir if has_local else "Helsinki-NLP/opus-mt-en-tr"
        print(f"[Opus-MT] Model yukleniyor ({'yerel' if has_local else 'Hugging Face'}): {source}")

        self._torch = torch
        self._device = device if (device == "cuda" and torch.cuda.is_available()) else "cpu"
        self._tokenizer = AutoTokenizer.from_pretrained(source)
        self._model = AutoModelForSeq2SeqLM.from_pretrained(source).to(self._device)
        self._model.eval()
        self.name = "opus"
        self.model = source
        print(f"[Opus-MT] Hazir (cihaz: {self._device})")

    def translate(self, text: str, src: str, tgt: str) -> str:
        if not text.strip():
            return text
        with self._torch.no_grad():
            inputs = self._tokenizer(text, return_tensors="pt", truncation=True, max_length=512).to(self._device)
            outputs = self._model.generate(**inputs, max_new_tokens=512)
            return self._tokenizer.decode(outputs[0], skip_special_tokens=True)


def make_handler(engine):
    class Handler(BaseHTTPRequestHandler):
        def _send_json(self, code: int, payload: dict):
            data = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def do_GET(self):
            parsed = urlparse(self.path)
            if parsed.path == "/health":
                self._send_json(200, {"status": "ok", "engine": engine.name, "model": engine.model})
                return

            if parsed.path != "/api/v4/translator":
                self._send_json(404, {"error": "Not found"})
                return

            qs = parse_qs(parsed.query)
            text = (qs.get("text") or [""])[0]
            src = norm_lang((qs.get("source") or ["en"])[0], "en")
            tgt = norm_lang((qs.get("target") or ["tr"])[0], "tr")
            if not text.strip():
                self._send_json(200, {"result": ""})
                return

            try:
                translated = engine.translate(text, src, tgt)
                self._send_json(200, {"result": translated})
            except Exception as ex:
                self._send_json(500, {"error": str(ex)})

        def log_message(self, format, *args):
            # Keep console quiet except errors.
            pass

    return Handler


def main():
    parser = argparse.ArgumentParser(description="MonRaido local offline translation server (Argos / Opus-MT)")
    parser.add_argument("--engine", choices=["argos", "opus"], required=True, help="Offline engine to run")
    parser.add_argument("--host", default="127.0.0.1", help="Bind host (default: 127.0.0.1)")
    parser.add_argument("--port", type=int, default=7860, help="Bind port (default: 7860)")
    parser.add_argument("--cache-dir", default=None, help="Path to Cache/OfflineModels")
    parser.add_argument("--model-dir", default=None, help="Override specific model folder")
    parser.add_argument("--device", choices=["cpu", "cuda"], default="cpu", help="Device for Opus-MT")
    args = parser.parse_args()

    cache_dir = os.path.abspath(args.cache_dir) if args.cache_dir else find_default_cache_dir()
    print(f"=== MonRaido Offline Ceviri Koprusu ({args.engine}) ===")
    print(f"Cache: {cache_dir}")

    engine = (
        ArgosEngine(cache_dir, args.model_dir)
        if args.engine == "argos"
        else OpusEngine(cache_dir, args.model_dir, args.device)
    )

    server = ThreadingHTTPServer((args.host, args.port), make_handler(engine))
    print(f"Hazir -> http://{args.host}:{args.port}/api/v4/translator")
    print("MonRaido veya oyun icinde 'NllbLocal' motorunu secip kullanabilirsiniz. Durdurmak icin Ctrl+C.")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\nKapatildi.")


if __name__ == "__main__":
    main()
