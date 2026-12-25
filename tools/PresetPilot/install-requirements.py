"""Install a qualified single-capability Studio profile alongside the default preset."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
for name in ('profile', 'build', 'baseline_output', 'preset_root'):
    parser.add_argument(name, type=Path)
args = parser.parse_args()


def read(path):
    return json.loads(path.read_bytes())


def digest(path):
    return 'sha256:' + hashlib.sha256(path.read_bytes()).hexdigest()


studio = read(args.profile / 'application.json')
source = args.build / 'input'
docs = source / 'composition'
cli = (args.preset_root / 'cli/keelchart.dll').resolve(strict=True)
destination = args.preset_root / 'presets' / studio['preset']
if destination.exists():
    parser.error('This profile is already installed.')
destination.parent.mkdir(parents=True, exist_ok=True)
with tempfile.TemporaryDirectory(dir=destination.parent) as tmp:
    root = Path(tmp) / 'preset'
    root.mkdir()
    for name in ('catalog', 'mappings', 'preset', 'inventory', 'intent'):
        shutil.copyfile(docs / (name + '.json'), root / (name + '.json'))
    variants = []
    application = read(docs / 'application.json')
    for key, inputs, output in [('baseline', args.profile, args.baseline_output),
                                ('reference', source, args.build / 'output')]:
        intent = read(docs / (studio[key] + '.json'))
        if intent != dict(read(root / 'intent.json'), capabilities=intent['capabilities']):
            raise ValueError('The variants must differ only in capability selection.')
        application['intent'] = intent
        (root / 'application.json').write_text(json.dumps(application))
        review = json.loads(subprocess.check_output(['dotnet', cli, 'requirements', 'application.json'], cwd=root))
        plan = review['plan']['composition']
        if key == 'reference' and (plan != read(docs / 'plan.json') or
                                   review['planDigest'] != read(output / 'application-requirements.json')['planDigest']):
            raise ValueError('The reference build differs from the installed plan.')
        folder = root / key
        folder.mkdir()
        shutil.copyfile(inputs / 'recipe.json', folder / 'recipe.json')
        shutil.copyfile(output / 'distribution.lock.json', folder / 'distribution.lock.json')
        if digest(folder / 'recipe.json') != read(folder / 'distribution.lock.json')['recipeSha256']:
            raise ValueError('Recipe does not match the reviewed lock.')
        shutil.copytree(inputs / 'bases', folder / 'bases')
        for target in plan['targets']:
            context = inputs / target['id']
            features = read(context / 'shells.json')['CShells']['Shells']['default']['Features']
            if set(features) != set(target['enabled']):
                raise ValueError('The host projection does not match the planned features.')
            shutil.copytree(context, folder / target['id'])
        (folder / 'plan.json').write_text(json.dumps(plan))
        variants.append(dict(directory=key, capabilities=intent['capabilities'], requirements=review['planDigest'],
                             recipe=digest(folder / 'recipe.json'), lock=digest(folder / 'distribution.lock.json'),
                             plan=digest(folder / 'plan.json')))
    integration = studio['integration']
    profile = dict(title=studio['name'], description=studio['description'], targets=studio['targets'],
                   variants=variants, defaults=variants[0]['capabilities'],
                   labels={k: v['title'] for k, v in studio['labels'].items()} |
                          {integration['provider']: integration['providerName']})
    (root / 'profile.json').write_text(json.dumps(profile, indent=2))
    root.rename(destination)
