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
          # Retirées par Stacy le 22/12/2026 après écoute : Québec (« ce n'est pas une voix québécoise »), Flandre, Kenya, Inde, Indonésie.
          'fr-de': 'de-DE-ChristophNeural', 'fr-it': 'it-IT-DiegoNeural', 'fr-es': 'es-ES-AlvaroNeural', 'fr-gb': 'en-GB-OliverNeural', 'fr-ru': 'ru-RU-DmitryNeural'}
ONLY_LANGS = [l for l in os.environ.get('LANGS', '').split(',') if l]  # ex. LANGS=fr-anime : seulement ces dossiers
FAST = {'BakGather': '+40%'}  # mécaniques à dire très vite (Stacy, 19/12 : « rapidement »)
SAY = {  # ce qui est dit quand le texte affiché se lit mal
    'fr': {'DraRain': 'Pluie de poison, petits œufs !', 'DraMelee': 'Corps à corps, colle le boss !', 'DraEggs': 'Les adz arrivent', 'DraHatch': 'Tue les petits adz !', 'S2DraupnirBlue': 'Draupnir bleu, deux fois', 'S2DraupnirPurple': 'Draupnir mauve, une fois',
           'LudraLaserRightLeft': 'Laser, de droite à gauche', 'LudraLaserLeftRight': 'Laser, de gauche à droite',
           'S2InOut': 'Intérieur, extérieur', 'RaidNoLook': "Don't look", 'S2FiveDraupnir': 'Cinq Draupnir de suite',
           'S2SpinLeft': 'Tourniquet, à gauche !', 'S2SpinRight': 'Tourniquet, à droite !', 'S2BackLeft': 'Inversé, à gauche !', 'S2BackRight': 'Inversé, à droite !',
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
    'BakCleave': 'Kliv, kliv', 'KetuAdds': 'Les monstres arrivent', 'LudraPizza': 'Pizza, pizza', 'S2Spin': 'Le tourbillon', 'DraLink': 'Le lien, le lien', 'DraBubble': 'La bulle, la bulle'}
def words(**say): return {'pre': [], 'post': [], 'say': {**PLAIN, **say}}
ACCENT['fr-it'] = words(LudraDodge='Attenzione! Esquive!', S2Dodge='Esquive, presto!', LudraGetOut='Sors de la zone, andiamo!', LudraSafe='Perfetto, tu peux sortir!',
    LudraMeteors='Mamma mia, des météores!', BalCircles='Éloigne-toi du boss, dai!', RaidNoLook='Ne regarde pas, capito?', LudraBingo='Bingo! Bellissimo!')
ACCENT['fr-gb'] = words(LudraDodge='Watch out! Esquive!', S2Dodge='Esquive, hurry up!', LudraGetOut='Sors de la zone, mate!', LudraSafe='Jolly good, tu peux sortir!',
    LudraMeteors='Oh dear, des météores!', BalCircles='Éloigne-toi du boss, please!', LudraBingo='Bingo! Lovely!')
# « Très cliché » (choisis par Stacy le 22/12/2026 après écoute) : le français est écrit dans l'orthographe de la langue de la voix, comme elle doit le
# prononcer. Toutes les mécaniques sont écrites à la main : une phrase manquante arrête le script.
CLICHE = {
'fr-de': {
 'KetuScythes': 'Achtung! Dee Fo! Dee grande Fo!', 'KetuAdds': 'Alarm! Lee Monster arriev!', 'KetuOrbs': 'Lees Orb! Schnell, lees Orb!',
 'LudraDodge': 'Achtung! Eskiwe, schnell, schnell!', 'LudraGetOut': 'Raus! Ssor dö la sohn, Dummkopf!', 'LudraBingo': 'Bingo! Jawohl!',
 'LudraSafe': 'Wunderbar! Tü pö ssortier!', 'LudraNorth': 'Lö Boss ett o Nor! Jawohl!', 'LudraZikel': 'Zikel! Achtung, Zikel!',
 'LudraMeteors': 'Mein Gott! Dee Meteor! Dee Meteor!', 'LudraSpit': 'Achtung! Kraschah dö fö!', 'LudraColor': 'Kulör! Kulör!',
 'LudraTornado': 'Tornado! Tornado! Mein Gott!', 'LudraWave': 'Draupnir! Dee Wahg!', 'LudraCross': 'Attack ang kroa!',
 'LudraLaserRightLeft': 'Laser! Dö droat a gohsch!', 'LudraLaserLeftRight': 'Laser! Dö gohsch a droat!', 'LudraPizza': 'Pizza! Pizza! Lecker!',
 'LudraOrbs': 'Lees Orb! Lees Orb!', 'RaidFirst': 'Draupnir! Dee Wahg!', 'RaidPuddle': 'Ühn flack! Igitt!', 'RaidGrab': 'Grab! Achtung, grab!',
 'RaidBombRoll': 'Bomben Roll! Ruhl, ruhl!', 'RaidNoLook': 'Nein, nein, nein! Nö rögard pa!', 'RaidChains': 'Lee Schähn! Lee Schähn!',
 'S2DraupnirBlue': 'Draupnir blö, dö foa!', 'S2DraupnirPurple': 'Draupnir mohf, ühn foa!', 'S2Crystal': 'Lö Kristall! Schnell!',
 'S2Bubble': 'Achtung! La Bühl!', 'S2Spin': 'Turbijong! Turbijong!', 'S2Jump': 'Bumper! Hopp, hopp!', 'S2PurpleTurn': 'Turnikeh! Ramass lees Ahm!',
 'S2Wall': 'Lö Mür! Achtung, lö Mür!', 'S2Souls': 'Lees Ahm! Lees Ahm!', 'S2Dodge': 'Eskiwe! Schnell!', 'S2Diamond': 'Lö Diamant! Wunderbar!',
 'S2SpinLeft': 'Turnikeh! A gohsch, a gohsch!', 'S2SpinRight': 'Turnikeh! A droat, a droat!', 'S2BackLeft': 'Ang werss! A gohsch!', 'S2BackRight': 'Ang werss! A droat!', 'S2FiveDraupnir': 'Ssänk Draupnir! Mein Gott!', 'S2DoubleLine': 'Dubbel Attack ang linje!',
 'S2InOut': 'Änterjör, exterjör!', 'S2Donut': 'Donat! Donat! Lecker!', 'BalPoles': 'Lee Potoh! Lee Potoh!', 'BalBlue': 'Blö! Blö!', 'BalRed': 'Ruhsch! Ruhsch!',
 'BalJump': 'Achtung! Il ssoht!', 'BalJumpYou': 'Achtung! Il ssoht ssür toa!', 'BalInner': 'Lö ssärkel, änterjör!', 'BalCircles': 'Eloannje-toa dü Boss, los, los!',
 'BalBlueYou': 'Blö ssür toa!', 'BalRedYou': 'Ruhsch ssür toa! Alarm!', 'BalPurple': 'Sohn mohf! Rest preh dü Boss!', 'BakPizzaRight': 'Pizza! A droat, a droat!',
 'BakPizzaLeft': 'Pizza! A gohsch, a gohsch!', 'BakGreen': 'Sohn wehrt! Wa dedang, los!', 'BakSoak': 'Sohk döwang! Schnell!', 'BakLine': 'Attack ang linje, döwang!',
 'BakSpread': 'Eloannje-toa! Raus!', 'BakSpreadYou': 'Eloannje-toa dees ohtr!', 'BakCleave': 'Klief! Achtung, klief!', 'BakSpin': 'Spin awang! Achtung!',
 'BakGather': 'Rökühl! Püi, röwjäng!', 'RaidBomb': 'Dee Bomb! Mein Gott, dee Bomb!',
 'DraRain': 'Plüi dö poasong! Pötieh ö, schnell!', 'DraBreath': 'Achtung! Lö ssufl, il turn!', 'DraFront': 'Ssufl döwang, troa foa!', 'DraTail': 'Kuh dö köh! Achtung!', 'DraCharge': 'Achtung! Dubbel scharsch!', 'DraPillar': 'Schnell! Wa o piljeh, los!', 'DraSafe': 'Wunderbar! Ssett bong, tü pö ssortier!', 'DraEggs': 'Alarm! Lees adds arriev!', 'DraHatch': 'Tü lee pötieh adds! Schnell!', 'DraLink': 'Lö ljäng! Lö ljäng!', 'DraLinkYou': 'Achtung! Lö ljäng ssür toa!', 'DraBubble': 'La Bühl! La Bühl!', 'DraBubbleYou': 'La Bühl ssür toa! Los!', 'DraMelee': 'Wa o kack! Koll lö Boss, los!', 'DraBlade': 'Dee lamm! Wa o piljeh, los!'},
'fr-es': {
 'KetuScythes': '¡Cuidado! ¡Las fos! ¡Las grandes fos!', 'KetuAdds': '¡Ay! ¡Le monstre arrive!', 'KetuOrbs': '¡Les orbe! ¡Les orbe!',
 'LudraDodge': '¡Ay, ay, ay! ¡Esquiva, rápido, rápido!', 'LudraGetOut': '¡Sorti de la zona, vamos, vamos!', 'LudraBingo': '¡Bingo! ¡Olé, olé!',
 'LudraSafe': '¡Olé! ¡Tu pé sortir, amigo!', 'LudraNorth': '¡Le bos e o nor, caramba!', 'LudraZikel': '¡Zikel! ¡Cuidado, Zikel!',
 'LudraMeteors': '¡Madre mía! ¡De meteoros! ¡De meteoros!', 'LudraSpit': '¡Cuidado! ¡Cracha de fe!', 'LudraColor': '¡Culer! ¡Culer!',
 'LudraTornado': '¡Tornado! ¡Tornado! ¡Madre mía!', 'LudraWave': '¡Draupnir! ¡La vag!', 'LudraCross': '¡Atac an cruá!',
 'LudraLaserRightLeft': '¡Láser! ¡De druat a goch!', 'LudraLaserLeftRight': '¡Láser! ¡De goch a druat!', 'LudraPizza': '¡Pizza! ¡Pizza!',
 'LudraOrbs': '¡Les orbe, amigo!', 'RaidFirst': '¡Draupnir! ¡La vag!', 'RaidPuddle': '¡Una flac! ¡Ay, una flac!', 'RaidGrab': '¡Grab! ¡Cuidado, grab!',
 'RaidBombRoll': '¡Bomba rol! ¡Rula, rula!', 'RaidNoLook': '¡No, no, no! ¡Ne regarda pa, hombre!', 'RaidChains': '¡Le chen! ¡Le chen!',
 'S2DraupnirBlue': '¡Draupnir ble, de fuá!', 'S2DraupnirPurple': '¡Draupnir mov, una fuá!', 'S2Crystal': '¡Le cristal, rápido!',
 'S2Bubble': '¡Cuidado! ¡La bul!', 'S2Spin': '¡Turbiyón! ¡Turbiyón!', 'S2Jump': '¡Bumper! ¡Salta, salta!', 'S2PurpleTurn': '¡Turniqué! ¡Ramás les am!',
 'S2Wall': '¡Le miur! ¡Cuidado, le miur!', 'S2Souls': '¡Les am! ¡Les am!', 'S2Dodge': '¡Esquiva, hombre!', 'S2Diamond': '¡Le diamán! ¡Qué bonito!',
 'S2SpinLeft': '¡Turniqué! ¡A goch, a goch!', 'S2SpinRight': '¡Turniqué! ¡A druat, a druat!', 'S2BackLeft': '¡An vers! ¡A goch!', 'S2BackRight': '¡An vers! ¡A druat!', 'S2FiveDraupnir': '¡Sanc Draupnir! ¡Madre mía!', 'S2DoubleLine': '¡Duble atac an liñe!',
 'S2InOut': '¡Interior, exterior!', 'S2Donut': '¡Donut! ¡Donut!', 'BalPoles': '¡Le potó! ¡Le potó!', 'BalBlue': '¡Ble! ¡Ble!', 'BalRed': '¡Ruch! ¡Ruch!',
 'BalJump': '¡Cuidado! ¡Il sot!', 'BalJumpYou': '¡Cuidado! ¡Il sot sur tuá!', 'BalInner': '¡El sercle interior!', 'BalCircles': '¡Eluañe tuá del bos, hombre!',
 'BalBlueYou': '¡Ble sur tuá!', 'BalRedYou': '¡Ruch sur tuá, caramba!', 'BalPurple': '¡Zona mov! ¡Resta pre del bos!', 'BakPizzaRight': '¡Pizza a druat!',
 'BakPizzaLeft': '¡Pizza a goch!', 'BakGreen': '¡Zona vert! ¡Va dedán, vamos!', 'BakSoak': '¡Souc deván! ¡Rápido!', 'BakLine': '¡Atac an liñe, deván!',
 'BakSpread': '¡Eluañe tuá, vamos!', 'BakSpreadYou': '¡Eluañe tuá de los otr!', 'BakCleave': '¡Cliv! ¡Cuidado, cliv!', 'BakSpin': '¡Spin aván! ¡Cuidado!',
 'BakGather': '¡Recula! ¡Y revián!', 'RaidBomb': '¡La bomba! ¡Ay, la bomba!',
 'DraRain': '¡Pluí de puasón! ¡Petí es, rápido!', 'DraBreath': '¡Cuidado! ¡Le sufle, il turne!', 'DraFront': '¡Sufle deván, tre fuá!', 'DraTail': '¡Cu de que! ¡Cuidado!', 'DraCharge': '¡Cuidado! ¡Duble charch!', 'DraPillar': '¡Va o pilié, rápido, rápido!', 'DraSafe': '¡Olé! ¡Sé bon, tu pé sortir!', 'DraEggs': '¡Ay! ¡Les ads arrive!', 'DraHatch': '¡Tu le petí ads! ¡Rápido!', 'DraLink': '¡Le lian! ¡Le lian!', 'DraLinkYou': '¡Cuidado! ¡Le lian sur tuá!', 'DraBubble': '¡La bul! ¡La bul!', 'DraBubbleYou': '¡La bul sur tuá, amigo!', 'DraMelee': '¡Va o cac! ¡Col le bos, vamos!', 'DraBlade': '¡Les lam! ¡Va o pilié, vamos!'},
'fr-ru': {
 'KetuScythes': 'Внимание! Ля фо! Ля гранд фо!', 'KetuAdds': 'Давай! Ле монстр арив!', 'KetuOrbs': 'Лез орб! Лез орб!',
 'LudraDodge': 'Внимание! Эскив, быстро, быстро!', 'LudraGetOut': 'Давай, давай! Сор де ля зон!', 'LudraBingo': 'Бинго! Хорошо!',
 'LudraSafe': 'Хорошо! Тю пё сортир!', 'LudraNorth': 'Лё босс этт о нор, товарищ!', 'LudraZikel': 'Зикель! Внимание, Зикель!',
 'LudraMeteors': 'Боже мой! Де метеор! Де метеор!', 'LudraSpit': 'Внимание! Краша де фё!', 'LudraColor': 'Кулёр! Кулёр!',
 'LudraTornado': 'Торнадо! Торнадо! Боже мой!', 'LudraWave': 'Драупнир! Ля ваг!', 'LudraCross': 'Атак ан круа!',
 'LudraLaserRightLeft': 'Лазер! Де друат а гош!', 'LudraLaserLeftRight': 'Лазер! Де гош а друат!', 'LudraPizza': 'Пицца! Пицца!',
 'LudraOrbs': 'Лез орб, товарищ!', 'RaidFirst': 'Драупнир! Ля ваг!', 'RaidPuddle': 'Юн фляк! Юн фляк!', 'RaidGrab': 'Граб! Внимание, граб!',
 'RaidBombRoll': 'Бомб ролл! Руль, руль!', 'RaidNoLook': 'Нет, нет, нет! Нё регард па!', 'RaidChains': 'Ле шен! Ле шен!',
 'S2DraupnirBlue': 'Драупнир блё, дё фуа!', 'S2DraupnirPurple': 'Драупнир мов, юн фуа!', 'S2Crystal': 'Лё кристаль! Быстро!',
 'S2Bubble': 'Внимание! Ля бюль!', 'S2Spin': 'Турбийон! Турбийон!', 'S2Jump': 'Бампер! Опа, опа!', 'S2PurpleTurn': 'Турнике! Рамасс лез ам!',
 'S2Wall': 'Лё мюр! Внимание, лё мюр!', 'S2Souls': 'Лез ам! Лез ам!', 'S2Dodge': 'Эскив! Быстро!', 'S2Diamond': 'Лё дьяман! Хорошо!',
 'S2SpinLeft': 'Турнике! А гош, а гош!', 'S2SpinRight': 'Турнике! А друат, а друат!', 'S2BackLeft': 'Анверс! А гош, а гош!', 'S2BackRight': 'Анверс! А друат, а друат!', 'S2FiveDraupnir': 'Сэнк Драупнир! Боже мой!', 'S2DoubleLine': 'Дубль атак ан линь!',
 'S2InOut': 'Энтерьёр, экстерьёр!', 'S2Donut': 'Донат! Донат!', 'BalPoles': 'Ле пото! Ле пото!', 'BalBlue': 'Блё! Блё!', 'BalRed': 'Руж! Руж!',
 'BalJump': 'Внимание! Иль сот!', 'BalJumpYou': 'Внимание! Иль сот сюр туа!', 'BalInner': 'Серкль энтерьёр!', 'BalCircles': 'Элуань туа дю босс, товарищ!',
 'BalBlueYou': 'Блё сюр туа!', 'BalRedYou': 'Руж сюр туа, товарищ!', 'BalPurple': 'Зон мов! Рест прэ дю босс!', 'BakPizzaRight': 'Пицца а друат!',
 'BakPizzaLeft': 'Пицца а гош!', 'BakGreen': 'Зон верт! Ва дедан, давай!', 'BakSoak': 'Соук деван! Быстро!', 'BakLine': 'Атак ан линь, деван!',
 'BakSpread': 'Элуань туа! Давай!', 'BakSpreadYou': 'Элуань туа дез отр!', 'BakCleave': 'Клив! Внимание, клив!', 'BakSpin': 'Спин аван! Внимание!',
 'BakGather': 'Рекюль, пюи ревьен!', 'RaidBomb': 'Ля бомб! Боже мой, ля бомб!',
 'DraRain': 'Плюи де пуазон! Пети зё, быстро!', 'DraBreath': 'Внимание! Лё суфль, иль турн!', 'DraFront': 'Суфль деван, труа фуа!', 'DraTail': 'Ку дё кё! Внимание!', 'DraCharge': 'Внимание! Дубль шарж!', 'DraPillar': 'Быстро! Ва о пилье, давай!', 'DraSafe': 'Хорошо, хорошо! Тю пё партир дю пилье!', 'DraEggs': 'Внимание! Лез адс арив!', 'DraHatch': 'Тю ле пети адс! Быстро!', 'DraLink': 'Лё льен! Лё льен!', 'DraLinkYou': 'Внимание! Лё льен сюр туа!', 'DraBubble': 'Ля бюль! Ля бюль!', 'DraBubbleYou': 'Ля бюль сюр туа! Давай!', 'DraMelee': 'Ва о кор а кор! Коль лё босс!', 'DraBlade': 'Ле лам! Ва о пилье, давай!'},
}
RATE = {'fr-anime': '+20%', 'fr-de': '+8%', 'fr-es': '+5%', 'fr-ru': '+8%', 'fr-gb': '+10%'}  # les moins faciles à comprendre, un peu plus lentes
def accented(lang, k, text):
    if lang in CLICHE: return CLICHE[lang][k]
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
        for attempt in range(8):  # la voix russe coupe une fois sur trois
            try:
                await edge_tts.Communicate(text, voice, rate=RATE[lang] if lang in CLICHE else FAST.get(k, RATE.get(lang, '+15%'))).save(path + '.part')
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
