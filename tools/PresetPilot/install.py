"""Install the operator-owned Core pilot from Keelchart and its qualified replay bundles."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
for name in ('acs', 'bundles', 'destination'):
    parser.add_argument(name, type=Path)
args = parser.parse_args()
fixture = args.acs / 'conformance/core-scheduling'
evidence = json.loads((fixture / 'results/arm64/builds.json').read_bytes())
if args.destination.exists():
    parser.error('Choose a new installation folder.')
args.destination.parent.mkdir(parents=True, exist_ok=True)
with tempfile.TemporaryDirectory(dir=args.destination.parent) as tmp:
    root = Path(tmp) / 'preset'
    subprocess.run(['dotnet', 'publish', args.acs / 'src/Keelchart.Cli', '-c', 'Release',
                    '-o', root / 'cli'], check=True)
    for name in ('catalog', 'mappings', 'preset', 'inventory'):
        shutil.copyfile(fixture / (name + '.json'), root / (name + '.json'))
    shutil.copyfile(fixture / 'core.json', root / 'intent.json')
    variants = []
    for key in ('stock', 'scheduled'):
        source = args.bundles / key
        for field, filename in [('recipe', 'recipe.json'), ('lock', 'distribution.lock.json'), ('plan', 'plan.json')]:
            if 'sha256:' + hashlib.sha256((source / filename).read_bytes()).hexdigest() != evidence[key][field]:
                raise ValueError(f'Unexpected {key} {filename}')
        plan = json.loads((source / 'plan.json').read_bytes())
        variants.append(dict(directory=key, capabilities=plan['intent']['capabilities'],
                             **{k: evidence[key][k] for k in ('recipe', 'lock', 'plan')}))
        shutil.copytree(source, root / key)
    profile = dict(title='Elsa Core', description='Author and run workflows with Server and Elsa Studio.',
                   targets={'server': 'Server', 'studio': 'Elsa Studio'}, variants=variants)
    (root / 'profile.json').write_text(json.dumps(profile, indent=2))
    root.rename(args.destination)
