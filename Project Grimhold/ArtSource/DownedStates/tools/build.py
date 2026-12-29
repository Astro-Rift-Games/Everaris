"""One command: recipes -> .aseprite + sheets (through the Aseprite MCP) -> GIFs -> checks.

    uv run --project <aseprite-mcp clone> python build.py --mcp <aseprite-mcp clone> [--clip Downed_Idle ...]

ASEPRITE_PATH must point at Aseprite. The previews of every skin are always rebuilt, so they cannot go stale.
"""
import argparse
import asyncio
import os
import subprocess
import sys
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client
from recipes import C, CLIPS, DIRS, HERE, write_json

ART = os.path.normpath(os.path.join(HERE, "..")).replace("\\", "/")


async def run(repo, clips):
    server = StdioServerParameters(command=sys.executable, args=["-m", "aseprite_mcp"], cwd=repo, env=dict(os.environ))
    async with stdio_client(server) as (r, w), ClientSession(r, w) as session:
        await session.initialize()
        gate = asyncio.Semaphore(3)

        async def one(clip, d):
            lua = (f'DS_ROOT = "{ART}"\nVS_CHAR = "{C.replace(chr(92), "/")}"\nDS_CLIP = "{clip}"\nDS_DIRS = {{ "{d}" }}\n'
                   f'dofile(DS_ROOT .. "/tools/build.lua")')
            async with gate:
                result = await session.call_tool("run_lua_script", {"script": lua})
            text = "".join(getattr(c, "text", "") for c in result.content).strip()
            print(text, flush=True)
            if result.isError or not text.startswith("OK "):
                raise SystemExit(f"{clip}_{d} failed")

        await asyncio.gather(*(one(c, d) for c in clips for d in DIRS))


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--mcp", required=True)
    ap.add_argument("--clip", nargs="*", default=list(CLIPS), choices=list(CLIPS))
    a = ap.parse_args()
    write_json()
    asyncio.run(run(a.mcp, a.clip))
    for script in ("previews.py", "verify.py"):
        code = subprocess.call([sys.executable, os.path.join(HERE, script)])
        if code:
            sys.exit(code)
