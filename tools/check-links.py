"""Check relative Markdown file links and local heading anchors without network access."""
import re
import sys
from pathlib import Path
from urllib.parse import unquote

root = Path(__file__).resolve().parent.parent
bad = []
for source in [*root.glob("*.md"), *root.glob("docs/**/*.md")]:
    content = re.sub(r"^```.*?^```", "", source.read_text(), flags=re.S | re.M)
    for link in re.findall(r"\]\(([^)\s]+)\)", content):
        if re.match(r"^[\w+.-]+:", link):
            continue
        path, _, anchor = unquote(link).partition("#")
        target = (source.parent / path).resolve() if path else source
        if not target.is_relative_to(root) or not target.exists():
            bad.append((source.name, link))
        elif anchor and target.suffix == ".md":
            headings = re.findall(r"^#+\s+(.+)$", target.read_text(), re.M)
            if anchor not in {re.sub(r"[^\w -]", "", h.lower()).replace(" ", "-") for h in headings}:
                bad.append((source.name, link))
if bad:
    sys.exit(f"Broken internal links {bad}")
print("Internal documentation links passed")
