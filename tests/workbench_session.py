"""Run a packaged engine on its own loopback port, temporary settings and browser."""
from contextlib import contextmanager, suppress
from pathlib import Path
import os
import subprocess
import tempfile

from playwright.sync_api import TimeoutError as PlaywrightTimeout, sync_playwright


@contextmanager
def workbench(engine):
    command = [str(engine/"python/python.exe"), "-I", "-B", "-X", "utf8", str(engine/"serve.py")]
    with tempfile.TemporaryDirectory() as temp, sync_playwright() as pw, tempfile.TemporaryFile() as logs, subprocess.Popen(
        command, cwd=engine, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=logs,
        env={**os.environ, "LOCALAPPDATA": temp}
    ) as proc:
        page = browser = None
        errors = []
        failed = False
        try:
            port = proc.stdout.readline().strip()
            if not port.isdigit():
                raise RuntimeError(f"EONStudio 测试服务没有返回端口，退出码 {proc.poll()}")
            base = "http://127.0.0.1:" + str(int(port))
            chrome = os.environ.get("CHROME", r"C:\Program Files\Google\Chrome\Application\chrome.exe")
            browser = pw.chromium.launch(executable_path=chrome)
            page = browser.new_page(viewport={"width": 1490, "height": 940})

            def on_error(error):
                print("page error", error, flush=True)
                errors.append(str(error))

            def listen(view):
                view.set_default_timeout(7000)
                view.on("pageerror", on_error)

            listen(page)
            page.context.on("page", listen)
            transport_errors = []
            http_errors = []

            def response(r):
                if r.status >= 400:
                    http_errors.append((r.status, r.url))
                    print("HTTP", r.status, r.url, flush=True)

            def dropped(request):
                transport_errors.append((request.failure, request.url))
                print("Request failed", request.failure, request.url, flush=True)

            page.on("response", response)
            page.on("requestfailed", dropped)
            page.on("console", lambda m: print("Browser:", m.text[:400], flush=True) if m.type == "error" else None)

            def enter(name):
                unified = name == "/multiscale.html?study=unified"
                # Only repeat navigation before any user action, and only after a
                # transport failure. Never retry a script error or failed assertion.
                for attempt in range(2):
                    transport_errors.clear()
                    http_errors.clear()
                    try:
                        page.goto(base+name, wait_until="domcontentloaded" if unified else "networkidle", timeout=30000)
                        if name.split("?", 1)[0] == "/multiscale.html":
                            page.locator("#module-search").wait_for(
                                state="visible" if unified else "attached", timeout=30000)
                        break
                    except PlaywrightTimeout:
                        if attempt or errors or http_errors or not transport_errors:
                            raise
                        print("Retrying initial navigation after an interrupted request", flush=True)
                page.keyboard.press("Escape")

            yield page, enter, errors
            assert not errors, errors
        except Exception:
            # A browser launch failure or closed page must not hide the first exception.
            if page is not None and not page.is_closed():
                with suppress(Exception):
                    print(page.locator("#status,#solver-route,#canvas-selection").all_text_contents())
                    if os.environ.get("WAVE_CAPTURES"):
                        page.screenshot(path=str(Path(os.environ["WAVE_CAPTURES"])/"failed.png"), timeout=3000)
            failed = True
            raise
        finally:
            if browser is not None:
                with suppress(Exception):
                    browser.close()
            with suppress(BrokenPipeError):
                proc.stdin.close()
            try:
                proc.wait(timeout=6)
            except subprocess.TimeoutExpired:
                proc.terminate()
                proc.wait(timeout=6)
            if failed:
                logs.seek(max(0, logs.seek(0, os.SEEK_END)-6000))
                print(logs.read().decode("utf8", errors="replace"))
