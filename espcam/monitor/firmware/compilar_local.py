"""Compila com o Arduino-ESP32 já instalado neste PC, sem baixar pacotes.

Usa os mesmos flags, bibliotecas IDF, linker e partições do pacote Arduino.
Alternativa: abrir DiagnosticoCAM.ino no Arduino IDE e selecionar AI Thinker ESP32-CAM.
"""
from concurrent.futures import ThreadPoolExecutor, as_completed
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ARDUINO = Path.home() / "AppData/Local/Arduino15/packages/esp32"
CORE = ARDUINO / "hardware/esp32/3.3.8"
SDK = ARDUINO / "tools/esp32-libs/3.3.8"
BIN = ARDUINO / "tools/esp-x32/2601/bin"
BUILD = HERE / "build"
DIST = HERE / "bin"
LIBRARIES = ("WiFi", "Network", "WebServer", "FS", "Hash", "ESPmDNS", "Preferences")


def path(p):
    return str(p).replace("\\", "/")


def run(args):
    result = subprocess.run([str(arg) for arg in args], capture_output=True, text=True, errors="replace")
    if result.returncode:
        raise RuntimeError(result.stdout + result.stderr)
    return result.stdout


def main():
    required = [CORE, SDK, BIN]
    for item in required:
        if not item.exists():
            raise RuntimeError(f"Pacote local ausente: {item}. Compile pelo Arduino IDE conforme README.md.")
    BUILD.mkdir(exist_ok=True)
    DIST.mkdir(exist_ok=True)
    sketch = HERE / "DiagnosticoCAM/DiagnosticoCAM.ino"
    cpp = BUILD / "DiagnosticoCAM.cpp"
    cpp.write_bytes(sketch.read_bytes())
    compiler = BIN / "xtensa-esp32-elf-g++.exe"
    c_compiler = BIN / "xtensa-esp32-elf-gcc.exe"
    definitions = ["-DF_CPU=240000000L", "-DARDUINO=10607", "-DARDUINO_ESP32_DEV", "-DARDUINO_ARCH_ESP32",
                   '-DARDUINO_BOARD="ESP32_DEV"', '-DARDUINO_VARIANT="esp32"', "-DARDUINO_PARTITION_huge_app",
                   '-DARDUINO_HOST_OS="windows"', "-DESP32=ESP32", "-DCORE_DEBUG_LEVEL=0", "-DBOARD_HAS_PSRAM",
                   "-mfix-esp32-psram-cache-issue", "-mfix-esp32-psram-cache-strategy=memw", "-DARDUINO_USB_CDC_ON_BOOT=0"]
    includes = [f"@{path(SDK / 'flags/defines')}", "-iprefix", path(SDK / "include") + "/",
                f"@{path(SDK / 'flags/includes')}", "-I" + path(SDK / "dio_qspi/include"),
                "-I" + path(CORE / "cores/esp32"), "-I" + path(CORE / "variants/esp32")]
    for library in LIBRARIES:
        includes.append("-I" + path(CORE / "libraries" / library / "src"))
    sources = [(cpp, False)]
    sources.extend((p, True) for p in (CORE / "cores/esp32").rglob("*") if p.suffix in (".cpp", ".c", ".S"))
    for library in LIBRARIES:
        sources.extend((p, False) for p in (CORE / "libraries" / library / "src").rglob("*") if p.suffix in (".cpp", ".c", ".S"))
    objects = []

    def compile_one(source, core):
        object_file = BUILD / (source.stem + "_" + hashlib.sha256(str(source).encode()).hexdigest()[:10] + ".o")
        kind = "cpp" if source.suffix == ".cpp" else "S" if source.suffix == ".S" else "c"
        command = [compiler if kind == "cpp" else c_compiler, "-MMD", "-c", f"@{path(SDK / ('flags/' + kind + '_flags'))}",
                   "-Os", "-Werror=return-type", *definitions, *includes]
        if core:
            command.append("-DARDUINO_CORE_BUILD")
        if kind == "S":
            command.extend(["-x", "assembler-with-cpp"])
        run([*command, source, "-o", object_file])
        return object_file

    print(f"Compilando {len(sources)} arquivos com Arduino-ESP32 3.3.8…", flush=True)
    with ThreadPoolExecutor(max_workers=8) as pool:
        futures = [pool.submit(compile_one, source, core) for source, core in sources]
        for i, future in enumerate(as_completed(futures), 1):
            objects.append(future.result())
            if i % 20 == 0:
                print(f"{i}/{len(sources)}", flush=True)
    object_list = BUILD / "objects.txt"
    object_list.write_text("\n".join('"' + path(obj) + '"' for obj in objects), encoding="utf-8")
    elf = BUILD / "DiagnosticoCAM.elf"
    run([compiler, "-Wl,--Map=" + path(BUILD / "DiagnosticoCAM.map"), "-L" + path(SDK / "lib"),
         "-L" + path(SDK / "ld"), "-L" + path(SDK / "dio_qspi"), "-Wl,--wrap=esp_panic_handler",
         "@" + path(SDK / "flags/ld_flags"), "@" + path(SDK / "flags/ld_scripts"),
         "-Wl,--start-group", "@" + path(object_list), "@" + path(SDK / "flags/ld_libs"), "-Wl,--end-group", "-Wl,-EL", "-o", elf])
    esptool = next((ARDUINO / "tools/esptool_py").glob("*/esptool.exe"))
    common = [esptool, "--chip", "esp32"]
    boot = DIST / "bootloader.bin"
    app = DIST / "DiagnosticoCAM.bin"
    partitions = DIST / "partitions.bin"
    for source, target in ((SDK / "bin/bootloader_dio_40m.elf", boot), (elf, app)):
        print(run([*common, "elf2image", "--flash-mode", "dio", "--flash-freq", "40m", "--flash-size", "4MB", "-o", target, source]))
    run([sys.executable, CORE / "tools/gen_esp32part.py", CORE / "tools/partitions/huge_app.csv", partitions])
    shutil.copyfile(CORE / "tools/partitions/boot_app0.bin", DIST / "boot_app0.bin")
    merged = DIST / "DiagnosticoCAM_completo.bin"
    print(run([*common, "merge-bin", "--flash-mode", "dio", "--flash-freq", "40m", "--flash-size", "4MB", "-o", merged,
               "0x1000", boot, "0x8000", partitions, "0xe000", DIST / "boot_app0.bin", "0x10000", app]))
    manifest = {"placa": "AI Thinker ESP32-CAM / ESP32 classico / OV2640", "arduino_esp32": "3.3.8",
                "offset_gravacao_completo": "0x0", "fonte_sha256": hashlib.sha256(sketch.read_bytes()).hexdigest(),
                "arquivo": merged.name, "sha256": hashlib.sha256(merged.read_bytes()).hexdigest(), "bytes": merged.stat().st_size,
                "aplicacao": {"arquivo": app.name, "offset": "0x10000", "bytes": app.stat().st_size,
                              "sha256": hashlib.sha256(app.read_bytes()).hexdigest()}}
    (DIST / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(run([BIN / "xtensa-esp32-elf-size.exe", elf]))
    print(f"Pronto: {merged}")


if __name__ == "__main__":
    main()
