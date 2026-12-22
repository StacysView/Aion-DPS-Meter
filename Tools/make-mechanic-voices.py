# Enregistre chaque mécanique de la barre d'incantation avec une voix neuronale (edge-tts), une fois pour toutes.
# Usage : python -I tools/make-mechanic-voices.py <dépôt> <dépôt>/Client/assets/sounds/mechanics [clés...]  (pip install edge-tts)
import asyncio, json, os, re, sys
import edge_tts
sys.stdout.reconfigure(encoding='utf-8')
repo = sys.argv[1]
d = json.load(open(os.path.join(repo, 'Client/assets/i18n/ui_strings.json'), encoding='utf-8-sig'))
VOICES = {'fr': 'fr-FR-RemyMultilingualNeural', 'en': 'en-US-GuyNeural', 'de': 'de-DE-ConradNeural',
          # accents au choix dans les Réglages (Stacy, 21/12/2026) : mêmes textes que le français, autre voix
          'fr-anime': 'ja-JP-NanamiNeural',  # anime : voix japonaise qui lit du français
          # même recette, demandée par Stacy le 22/12/2026 : une vraie voix étrangère fait l'accent toute seule. Choisies sur 27 voix relues par
          # Whisper (note de compréhension : France 0,99, anime 0,77). Les voix d'Allemagne (0,41) sont incompréhensibles en français : l'Autriche.
          'fr-ca': 'fr-CA-ThierryNeural', 'fr-de': 'de-AT-JonasNeural', 'fr-nl': 'nl-BE-ArnaudNeural', 'fr-it': 'it-IT-DiegoNeural',
          'fr-es': 'es-ES-AlvaroNeural', 'fr-gb': 'en-GB-OliverNeural', 'fr-ke': 'sw-KE-RafikiNeural', 'fr-in': 'hi-IN-MadhurNeural',
          'fr-id': 'id-ID-ArdiNeural'}  # l'Indonésie : pas de voix de Papouasie-Nouvelle-Guinée, c'est la voisine sur la même île
ONLY_LANGS = [l for l in os.environ.get('LANGS', '').split(',') if l]  # ex. LANGS=fr-anime : seulement ces dossiers
FAST = {'BakGather': '+40%'}  # mécaniques à dire très vite (Stacy, 19/12 : « rapidement »)
SAY = {  # ce qui est dit quand le texte affiché se lit mal
    'fr': {'S2DraupnirBlue': 'Draupnir bleu, deux fois', 'S2DraupnirPurple': 'Draupnir mauve, une fois',
           'LudraLaserRightLeft': 'Laser, de droite à gauche', 'LudraLaserLeftRight': 'Laser, de gauche à droite',
           'S2InOut': 'Intérieur, extérieur', 'RaidNoLook': "Don't look", 'S2FiveDraupnir': 'Cinq Draupnir de suite',
           'S2PurpleTurn': 'Tourniquet et âmes', 'S2Donut': 'Doneute', 'BalPurple': 'Zone mauve, reste au corps à corps', 'BakGather': 'Recule, puis cac', 'BalBlueYou': 'Bleu sur toi', 'BalRedYou': 'Rouge sur toi'},
    'en': {'S2DraupnirBlue': 'Blue Draupnir, twice', 'S2DraupnirPurple': 'Purple Draupnir, once',
           'LudraLaserRightLeft': 'Laser, right to left', 'LudraLaserLeftRight': 'Laser, left to right', 'S2FiveDraupnir': 'Five Draupnir in a row'},
    'de': {'S2DraupnirBlue': 'Blauer Draupnir, zweimal', 'S2DraupnirPurple': 'Lila Draupnir, einmal',
           'LudraLaserRightLeft': 'Laser, rechts nach links', 'LudraLaserLeftRight': 'Laser, links nach rechts', 'S2FiveDraupnir': 'Fünf Draupnir hintereinander'},
}
# Accents bien clichés (Stacy, 21/12/2026 : « en mode Estie câlisse, faut dodge là »). L'info d'abord : le cliché va surtout APRÈS
# la mécanique (jamais avant un texte long), une phrase faite main pour les plus fréquentes. Choix fixe par clé (pas de hasard).
ACCENT = {
}
ACCENT['fr-anime'] = {'pre': ['Nani?! ', 'Yamete! ', 'Kyaa! '], 'post': [', baka!', ', senpai!', ', desu!', ', sugoi!', ', dattebayo!'],
    'say': {'LudraDodge': 'Naniii?! Esquive, baka!', 'S2Dodge': 'Kyaa! Esquive, senpai!', 'LudraGetOut': 'Sors de la zone, onegai!',
            'BalCircles': 'Éloigne-toi du boss, baka!', 'LudraMeteors': 'Sugoi! Des météores, desu!', 'RaidNoLook': 'Yamete! Ne regarde pas, senpai!',
            'LudraSafe': 'Yatta! Tu peux sortir, senpai!', 'LudraBingo': 'Bingo desu!', 'LudraNorth': 'Le boss est au nord, dattebayo!'}}
# Les accents du 22/12/2026 : le texte normal partout (en 21/12, un cliché sur chaque phrase : « trop redondant »), un vrai mot du pays sur une
# dizaine de phrases seulement, chaque mot une seule fois, et toujours l'information en français.
PLAIN = {'RaidNoLook': 'Ne regarde pas', 'BakGather': 'Recule, puis reviens', 'BalPurple': 'Zone mauve, reste près du boss',
    # un mot seul et court se perd avec un accent : un article ou une répétition laisse le temps de l'attraper ; « Kliv » : cleave, lu à la française
    'KetuOrbs': 'Les orbes', 'LudraOrbs': 'Les orbes', 'RaidPuddle': 'Une flaque', 'RaidChains': 'Les chaînes', 'BalPoles': 'Les poteaux', 'S2Souls': 'Les âmes',
    'S2Crystal': 'Le cristal', 'S2Diamond': 'Le diamant', 'S2Donut': 'Donut, donut', 'BalBlue': 'Bleu, bleu', 'BalRed': 'Rouge, rouge', 'LudraCross': 'Attaque en croix',
    'BakCleave': 'Kliv, kliv', 'KetuAdds': 'Les monstres arrivent', 'LudraPizza': 'Pizza, pizza', 'S2Spin': 'Le tourbillon'}
def words(**say): return {'pre': [], 'post': [], 'say': {**PLAIN, **say}}
ACCENT['fr-ca'] = words(LudraDodge='Esquive, tabarnak!', S2Dodge='Envoye, esquive!', LudraGetOut='Sors de la zone, mon chum!', LudraSafe='Tu peux sortir, tiguidou!',
    LudraMeteors='Des météores, câlisse!', BalCircles='Tasse-toi du boss!', RaidNoLook='Regarde pas, ostie!', BakSpread='Tasse-toi, là!')
ACCENT['fr-de'] = words(LudraDodge='Achtung! Esquive!', S2Dodge='Esquive, schnell!', LudraGetOut='Raus! Sors de la zone!', LudraSafe='Wunderbar, tu peux sortir!',
    LudraMeteors='Météores! Mein Gott!', BalCircles='Éloigne-toi du boss, los!', RaidNoLook='Nein! Ne regarde pas!', LudraBingo='Bingo! Jawohl!')
ACCENT['fr-nl'] = words(LudraDodge='Amai, esquive!', S2Dodge='Esquive, allez, hop!', LudraGetOut='Sors de la zone, manneke!', LudraSafe='Tu peux sortir, plezant!',
    LudraMeteors='Des météores, potverdekke!', BalCircles='Éloigne-toi du boss, komaan!', LudraBingo='Bingo, goed zo!')
ACCENT['fr-it'] = words(LudraDodge='Attenzione! Esquive!', S2Dodge='Esquive, presto!', LudraGetOut='Sors de la zone, andiamo!', LudraSafe='Perfetto, tu peux sortir!',
    LudraMeteors='Mamma mia, des météores!', BalCircles='Éloigne-toi du boss, dai!', RaidNoLook='Ne regarde pas, capito?', LudraBingo='Bingo! Bellissimo!')
ACCENT['fr-es'] = words(LudraDodge='¡Cuidado! Esquive!', S2Dodge='Esquive, rápido!', LudraGetOut='Sors de la zone, vamos!', LudraSafe='Muy bien, tu peux sortir!',
    LudraMeteors='¡Madre mía! Des météores!', BalCircles='Éloigne-toi du boss, venga!', RaidNoLook='Ne regarde pas, hombre!', LudraBingo='Bingo! ¡Olé!')
ACCENT['fr-gb'] = words(LudraDodge='Watch out! Esquive!', S2Dodge='Esquive, hurry up!', LudraGetOut='Sors de la zone, mate!', LudraSafe='Jolly good, tu peux sortir!',
    LudraMeteors='Oh dear, des météores!', BalCircles='Éloigne-toi du boss, please!', LudraBingo='Bingo! Lovely!')
ACCENT['fr-ke'] = words(LudraDodge='Hatari! Esquive!', S2Dodge='Esquive, haraka!', LudraGetOut='Sors de la zone, twende!', LudraSafe='Hakuna matata, tu peux sortir!',
    LudraMeteors='Météores! Pole pole, non, vite!', BalCircles='Éloigne-toi du boss, rafiki!', LudraBingo='Bingo! Safi sana!')
ACCENT['fr-in'] = words(LudraDodge='Arre! Esquive!', S2Dodge='Esquive, jaldi!', LudraGetOut='Sors de la zone, chalo!', LudraSafe='Accha, tu peux sortir!',
    LudraMeteors='Baap re! Des météores!', BalCircles='Éloigne-toi du boss, bhai!', LudraBingo='Bingo! Shabash!')
ACCENT['fr-id'] = words(LudraDodge='Awas! Esquive!', S2Dodge='Esquive, cepat!', LudraGetOut='Sors de la zone, ayo!', LudraSafe='Mantap, tu peux sortir!',
    LudraMeteors='Aduh! Des météores!', BalCircles='Éloigne-toi du boss, teman!', LudraBingo='Bingo! Bagus!')
RATE = {'fr-anime': '+20%', 'fr-ke': '+5%', 'fr-in': '+5%', 'fr-id': '+5%', 'fr-gb': '+10%'}  # les moins faciles à comprendre, un peu plus lentes
def accented(lang, k, text):
    a = ACCENT.get(lang)
    if not a: return text
    if k in a['say']: return a['say'][k]
    h = sum(map(ord, k))
    if not a['post']: return text
    t = text.rstrip('.!')
    if len(t) <= 12 and h % 3 == 0: return a['pre'][h % len(a['pre'])] + t[0].lower() + t[1:] + '!'
    return t + a['post'][h % len(a['post'])]
def clean(t):
    t = t.replace('/', ', ').replace('→', 'vers').replace(' : ', ', ')
    return re.sub(r'\s*\(x(\d)\)', r', \1 fois', t)
async def one(gate, lang, voice, out, k):
    base = lang[:2]
    text = accented(lang, k, SAY[base].get(k) or clean(d['Combat.Mechanic.' + k].get(base) or d['Combat.Mechanic.' + k]['en']))
    path = os.path.join(out, k + '.mp3')
    if os.environ.get('MISSING') == '1' and os.path.exists(path): return  # MISSING=1 : reprend là où ça s'est arrêté
    async with gate:
        for attempt in range(4):
            try:
                await edge_tts.Communicate(text, voice, rate=FAST.get(k, RATE.get(lang, '+15%'))).save(path + '.part')
                os.replace(path + '.part', path); break
            except Exception as e:
                print('retry', lang, k, type(e).__name__); await asyncio.sleep(3)
        else: print('ÉCHEC', lang, k)
    print(lang, k, '->', text)
async def main():
    keys = [k[16:] for k in d if k.startswith('Combat.Mechanic.')]
    only = sys.argv[3:]
    gate = asyncio.Semaphore(6)
    jobs = []
    for lang, voice in VOICES.items():
        if ONLY_LANGS and lang not in ONLY_LANGS: continue
        out = os.path.join(sys.argv[2], lang); os.makedirs(out, exist_ok=True)
        if lang == 'fr' and not only and not ONLY_LANGS: continue
        jobs += [one(gate, lang, voice, out, k) for k in keys if not only or k in only]
    await asyncio.gather(*jobs)
asyncio.run(main())
