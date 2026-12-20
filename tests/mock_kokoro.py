"""Test-only pipe peer. No audio device, model, network or third-party imports."""
import sys
import time

flag, voice, rate = sys.argv[1:]
text = sys.stdin.buffer.read().decode("utf-8")
if flag != "--render" or voice not in ("zf_001", "zm_010") or rate != "-2":
    sys.exit(3)
if text == "模拟中断":
    time.sleep(10)
if text == "模拟错误":
    sys.exit(4)
if text != "公园有两只小鸟。\n它们在唱歌。":
    sys.exit(5)
pcm = (b"\x01\x00" if voice == "zf_001" else b"\x02\x00") * 2400
sys.stdout.buffer.write(b"SVK1" + len(pcm).to_bytes(4, "little") + pcm)
