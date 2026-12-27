"""Check the local documentation links and the example mod's dependency declaration."""
import json
from pathlib import Path
import re

root = Path(__file__).resolve().parents[1]
docs = root / "docs"
pages = [*root.glob("*.md"), *docs.glob("*.md")]
# Only docs/ is published. Source examples must point to the repository.
source_url = "https://github.com/DreadMob/ArcanumLib/blob/master/"
links = 0
for page in pages:
    text = page.read_text(encoding="utf-8-sig")
    targets = [page.parent / link.split("#")[0] for link in re.findall(r"\]\(([^\s)]+)\)", text)
               if not link.startswith(("https:", "http:", "{", "#", "/"))]
    targets.extend(docs / name for name in re.findall(r"{% link (\S+) %}", text))
    if page.parent == docs:
        for target in targets:
            if not target.resolve().is_relative_to(docs):
                raise ValueError(f"Outside the Pages source in {page.name}: {target}")
        targets.extend(root / path for path in re.findall(
            r"\]\(" + re.escape(source_url) + r"([^#\s)]+)", text))
    for target in targets:
        if not target.exists():
            raise ValueError(f"Missing link in {page.name}: {target}")
        links += 1

index = (docs / "index.md").read_text(encoding="utf-8-sig")
sections = {p.name for p in docs.glob("*.md")} - {"index.md"}
missing = sections - set(re.findall(r"{% link (\S+) %}", index))
if missing:
    raise ValueError(f"Pages missing from docs/index.md: {sorted(missing)}")

guide = (docs / "GettingStarted.md").read_text(encoding="utf-8")
example = json.loads((root / "tests/Consumer/modinfo.json").read_text(encoding="utf-8"))
library = json.loads((root / "resources/modinfo.json").read_text(encoding="utf-8"))
if json.loads(guide.split("```json\n")[1].split("```")[0]) != example:
    raise ValueError("Getting Started manifest differs from the compiled example")
if example["dependencies"][library["modid"]] != library["version"]:
    raise ValueError("Update the consumer's library dependency")
print(f"Checked {links} documentation links, {len(sections)} sections and the example manifest")
