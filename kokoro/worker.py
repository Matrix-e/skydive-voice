"""Optional local Kokoro worker. One request per process. Stdout is PCM only."""
import hashlib
import json
import os
from pathlib import Path
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]
REPO = "hexgrad/Kokoro-82M-v1.1-zh"
REVISION = "01e7505bd6a7a2ac4975463114c3a7650a9f7218"
PACK = ROOT / "models" / "Kokoro-82M-v1.1-zh"
ENV = ROOT / "runtime" / "kokoro"
READY = ENV / "skydive-zh.ok"
VOICES = ("zf_001", "zm_010")
FILES = {
    "config.json": (3228, "bc333efa5ce4ceff433c8c8e5d027a1eca0166001e4e4a62bea2d26ff7a46890"),
    "kokoro-v1_1-zh.pth": (327247856, "b1d8410fa44dfb5c15471fd6c4225ea6b4e9ac7fa03c98e8bea47a9928476e2b"),
    "voices/zf_001.pt": (523331, "9bdc9a87e13e9bb1ea3e7803259c2ecbfebaeeb2ff80b5d0c76df1a464c1c962"),
    "voices/zm_010.pt": (523331, "d2eeba86192eee269f600ca6821038034abd017532a1fe68ff7b0e86c2983b2a"),
}
MAX_BYTES = 48000 * 180


def verify_assets(base=PACK, check_crc=False):
    for name, (size, digest) in FILES.items():
        path = base / name
        if path.stat().st_size != size:
            raise ValueError("asset length")
        with path.open("rb") as stream:
            if hashlib.file_digest(stream, "sha256").hexdigest() != digest:
                raise ValueError("asset hash")
        if check_crc and name.endswith((".pt", ".pth")):
            with zipfile.ZipFile(path) as archive:
                if archive.testzip() is not None:
                    raise ValueError("asset CRC")
    config = json.loads((base / "config.json").read_bytes())
    if config.get("n_token") != 178 or config.get("style_dim") != 128:
        raise ValueError("model config")
    return config


def offline(event, args):
    if event in {"socket.connect", "socket.sendto", "socket.getaddrinfo", "socket.gethostbyname",
                 "subprocess.Popen", "os.system", "os.startfile"}:
        raise PermissionError("offline worker")


def engine():
    config = verify_assets()
    cache = ENV / "cache"
    cache.mkdir(exist_ok=True)
    os.environ.update(HF_HUB_OFFLINE="1", TRANSFORMERS_OFFLINE="1", HF_HUB_DISABLE_TELEMETRY="1",
                      DO_NOT_TRACK="1", HF_HOME=str(cache), TORCH_HOME=str(cache / "torch"),
                      TEMP=str(cache), TMP=str(cache), TMPDIR=str(cache), TORCH_FORCE_WEIGHTS_ONLY_LOAD="1",
                      CUDA_VISIBLE_DEVICES="", TOKENIZERS_PARALLELISM="false")
    sys.addaudithook(offline)
    from importlib.metadata import version
    for name, required in (("kokoro", "0.9.4"), ("misaki", "0.9.4"), ("torch", "2.8.0"),
                           ("transformers", "4.51.3")):
        if version(name).split("+")[0] != required:
            raise RuntimeError("version")
    import torch
    from kokoro import KModel, KPipeline
    torch.set_num_threads(min(4, os.cpu_count() or 1))
    model = KModel(repo_id=REPO, config=config, model=str(PACK / "kokoro-v1_1-zh.pth")).to("cpu").eval()
    pipeline = KPipeline(lang_code="z", repo_id=REPO, model=model)

    def render(voice, rate, text):
        if voice not in VOICES or not -10 <= rate <= 10 or not text.strip() or len(text) > 2048:
            raise ValueError("request")
        style = torch.load(PACK / "voices" / (voice + ".pt"), map_location="cpu", weights_only=True)
        if tuple(style.shape) != (510, 1, 256) or not torch.isfinite(style).all():
            raise ValueError("voice")
        pcm = bytearray()
        with torch.inference_mode():
            for result in pipeline(text, voice=style, speed=2 ** (rate / 10)):
                samples = result.audio
                if samples is None or samples.ndim != 1 or not torch.isfinite(samples).all():
                    raise ValueError("audio")
                if len(pcm) + samples.numel() * 2 > MAX_BYTES:
                    raise ValueError("duration")
                pcm.extend((samples.clamp(-1, 1) * 32767).round().to(torch.int16).cpu().numpy().tobytes())
        if len(pcm) < 480 or not any(pcm):
            raise ValueError("empty audio")
        return pcm
    return render


def main(args):
    if args == ["--verify-assets"]:
        verify_assets(check_crc=True)
        print("PASS 4 files, sizes, SHA-256, archive CRCs and config", REVISION)
        return
    if Path(sys.executable).resolve() != (ENV / "Scripts" / "python.exe").resolve():
        raise RuntimeError("project runtime required")
    proof = hashlib.sha256(Path(__file__).read_bytes()).hexdigest()
    out = sys.stdout.buffer
    # Keep library diagnostics away from the binary protocol and from logs.
    silence = open(os.devnull, "w", encoding="utf-8")
    sys.stdout = sys.stderr = silence
    if args == ["--check"]:
        READY.unlink(missing_ok=True)
        render = engine()
        first, second = (render(v, 0, "今天是晴天，我们一起去公园。") for v in VOICES)
        if first == second or min(len(first), len(second)) < 24000:
            raise ValueError("voice self-test")
        READY.write_text(proof, encoding="ascii")
        out.write(f"PASS self-test PCM bytes {len(first)} {len(second)}\n".encode("ascii"))
        return
    if len(args) != 3 or args[0] != "--render" or READY.read_text(encoding="ascii") != proof:
        raise ValueError("unverified worker")
    text = sys.stdin.buffer.read(8193)
    if len(text) > 8192:
        raise ValueError("text length")
    pcm = engine()(args[1], int(args[2]), text.decode("utf-8"))
    out.write(b"SVK1" + len(pcm).to_bytes(4, "little") + pcm)
    out.flush()


if __name__ == "__main__":
    try:
        main(sys.argv[1:])
    except Exception as error:
        # Never echo a request, path, model output or a provider exception.
        print("Kokoro unavailable", type(error).__name__, file=sys.__stderr__)
        sys.exit(1)
