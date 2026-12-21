# Enregistre chaque mécanique de la barre d'incantation avec une voix neuronale (edge-tts), une fois pour toutes.
# Usage : python -I tools/make-mechanic-voices.py <dépôt> <dépôt>/Client/assets/sounds/mechanics [clés...]  (pip install edge-tts)
import asyncio, json, os, re, sys
import edge_tts
repo = sys.argv[1]
d = json.load(open(os.path.join(repo, 'Client/assets/i18n/ui_strings.json'), encoding='utf-8-sig'))
VOICES = {'fr': 'fr-FR-RemyMultilingualNeural', 'en': 'en-US-GuyNeural', 'de': 'de-DE-ConradNeural',
          # accents au choix dans les Réglages (Stacy, 21/12/2026) : mêmes textes que le français, autre voix
          'fr-ca': 'fr-CA-ThierryNeural', 'fr-be': 'fr-BE-GerardNeural', 'fr-ch': 'fr-CH-FabriceNeural', 'fr-sud': 'fr-FR-HenriNeural',
          'fr-jm': 'en-US-GuyNeural', 'fr-anime': 'ja-JP-NanamiNeural'}  # jamaïcain : voix anglaise qui lit du français ; anime : voix japonaise
ONLY_LANGS = [l for l in os.environ.get('LANGS', '').split(',') if l]  # ex. LANGS=fr-ca,fr-be : seulement ces dossiers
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
    'fr-ca': {'pre': ['Tabarnak, ', 'Câlisse, ', 'Hostie, ', 'Ben voyons, '],
              'post': [', là!', ', mon chum!', ', ostie!', ", c'est l'boutte!", ', envoye!'],
              'say': {'LudraDodge': "Estie d'câlisse, faut dodge, là!", 'S2Dodge': 'Esti, faut dodge, là!',
                      'LudraGetOut': 'Décâlisse de la zone, mon chum!', 'BalCircles': 'Tasse-toé du boss, tabarnak!',
                      'BakSpread': 'Tasse-toé, là!', 'BakSpreadYou': 'Tasse-toé des autres, ostie!',
                      'LudraSafe': "C'est correct, tu peux sortir, là.", 'BakGather': 'Recule, pis reviens au cac, envoye!',
                      'LudraMeteors': 'Des météores, sacrament!', 'RaidNoLook': 'Regarde pas, câlisse!',
                      'LudraBingo': 'Bingo, mon chum!', 'BalInner': 'Cercle intérieur, envoye, envoye!'}},
    'fr-be': {'pre': ['Allez, ', 'Oufti, ', 'Sais-tu, '],
              'post': [', une fois!', ', hein!', ', sais-tu!', ', fieu!', ', allez!'],
              'say': {'LudraDodge': 'Esquive, une fois!', 'S2Dodge': 'Allez, esquive, une fois!',
                      'LudraGetOut': 'Sors de là, une fois, hein!', 'BalCircles': 'Allez, recule du boss, fieu!',
                      'LudraSafe': "C'est bon, tu peux sortir, allez!", 'LudraMeteors': 'Des météores! Pire que la drache, hein!',
                      'BakGather': 'Recule, puis reviens au cac, une fois!', 'RaidNoLook': 'Regarde pas, hein, sinon c\'est fini, une fois!',
                      'BakSpread': 'Écarte-toi, une fois!', 'LudraBingo': 'Bingo, sais-tu!'}},
    'fr-ch': {'pre': ['Alors, ', 'Tranquille, '],
              'post': [', hein.', ', tout gentiment.', ', gentiment.', ", y'a pas le feu au lac."],
              'say': {'LudraDodge': 'Tranquille... esquive, gentiment, hein.', 'LudraGetOut': 'Sors de la zone, quand tu as le temps, hein.',
                      'LudraMeteors': "Des météores. Y'a pas le feu au lac. Ah si, en fait.", 'BalCircles': 'Éloigne-toi du boss, tout gentiment.',
                      'LudraSafe': 'Voilà. Tu peux sortir, sans te presser.', 'RaidNoLook': 'Regarde pas, hein. Ça serait dommage.'}},
    'fr-sud': {'pre': ['Oh fan de chichourle, ', 'Peuchère, ', 'Oh con, ', 'Vé, ', 'Oh pinaise, '],
               'post': [', peuchère!', ', con!', ', oh fada!', ', té!', ", c'est la cagade!", ', oh bonne mère!'],
               'say': {'LudraDodge': 'Oh fan, esquive, fada!', 'S2Dodge': 'Esquive, con, esquive!',
                       'LudraGetOut': 'Sors de là, tu vas te faire cramer, peuchère!', 'LudraMeteors': 'Oh con, ça tombe comme à la Canebière!',
                       'BalCircles': 'Oh, recule du boss, fada!', 'RaidNoLook': 'Regarde pas, malheureux!',
                       'LudraSafe': "C'est bon, tu peux sortir, té.", 'BakGather': 'Recule, et reviens au cac, oh fada!'}},
}
ACCENT['fr-sud']['say'].update({'BakSpread': "Écarte-toi, con, t'es tanqué là!", 'LudraBingo': 'Bingo, peuchère! Allez l\'OM!',
    'BalInner': 'Le cercle intérieur, oh fada, on se dépêche!'})
ACCENT['fr-jm'] = {'pre': ['Yo man, ', 'Ya man, '], 'post': [', yeah man!', ', mon frère!', ', respect!', ', ya man!', ', tranquille, man!'],
    'say': {'LudraDodge': 'Yo man, esquive, ya man! Respect.', 'S2Dodge': 'Esquive, mon frère, yeah man!',
            'LudraGetOut': 'Sors de la zone, mon frère, yeah man!', 'BalCircles': 'Recule du boss, man, tranquille!',
            'LudraMeteors': 'Météores, man! Ça tombe du ciel, ya man!', 'RaidNoLook': 'Regarde pas, man. No problem.',
            'LudraSafe': "C'est bon, man, sors tranquille. Respect.", 'LudraBingo': 'Bingo, ya man!'}}
ACCENT['fr-anime'] = {'pre': ['Nani?! ', 'Yamete! ', 'Kyaa! '], 'post': [', baka!', ', senpai!', ', desu!', ', sugoi!', ', dattebayo!'],
    'say': {'LudraDodge': 'Naniii?! Esquive, baka!', 'S2Dodge': 'Kyaa! Esquive, senpai!', 'LudraGetOut': 'Sors de la zone, onegai!',
            'BalCircles': 'Éloigne-toi du boss, baka!', 'LudraMeteors': 'Sugoi! Des météores, desu!', 'RaidNoLook': 'Yamete! Ne regarde pas, senpai!',
            'LudraSafe': 'Yatta! Tu peux sortir, senpai!', 'LudraBingo': 'Bingo desu!', 'LudraNorth': 'Le boss est au nord, dattebayo!'}}
RATE = {'fr-ch': '+0%', 'fr-anime': '+20%'}  # le Suisse prend son temps (un peu)
def accented(lang, k, text):
    a = ACCENT.get(lang)
    if not a: return text
    if k in a['say']: return a['say'][k]
    h = sum(map(ord, k))
    t = text.rstrip('.!')
    if len(t) <= 12 and h % 3 == 0: return a['pre'][h % len(a['pre'])] + t[0].lower() + t[1:] + '!'
    return t + a['post'][h % len(a['post'])]
def clean(t):
    t = t.replace('/', ', ').replace('→', 'vers').replace(' : ', ', ')
    return re.sub(r'\s*\(x(\d)\)', r', \1 fois', t)
async def main():
    keys = [k[16:] for k in d if k.startswith('Combat.Mechanic.')]
    only = sys.argv[3:] 
    for lang, voice in VOICES.items():
        if ONLY_LANGS and lang not in ONLY_LANGS: continue
        out = os.path.join(sys.argv[2], lang); os.makedirs(out, exist_ok=True)
        if lang == 'fr' and not only and not ONLY_LANGS: continue
        for k in keys:
            if only and k not in only: continue
            base = lang[:2]
            text = accented(lang, k, SAY[base].get(k) or clean(d['Combat.Mechanic.' + k].get(base) or d['Combat.Mechanic.' + k]['en']))
            for attempt in range(4):
                try:
                    await edge_tts.Communicate(text, voice, rate=FAST.get(k, RATE.get(lang, '+15%'))).save(os.path.join(out, k + '.mp3')); break
                except Exception as e:
                    print('retry', lang, k, type(e).__name__); await asyncio.sleep(3)
            print(lang, k, '->', text)
asyncio.run(main())
