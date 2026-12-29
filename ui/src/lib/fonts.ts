const FACES = ['340 15px Geologica', '330 12px "Martian Mono"'].flatMap(font => ['Жж', 'Ww'].map(text => [font, text]))

/** Ждёт шрифты: до них ширина надписей измерится неверно. Пока таблица стилей не подключилась, load отвечает пустым списком, поэтому спрашиваем ещё раз. */
export async function typefaces() {
  for (let i = 0; i < 60; i++) {
    const got = await Promise.all(FACES.map(([font, text]) => document.fonts.load(font, text).catch(() => [])))
    if (got.every(g => g.length)) return
    await new Promise(r => setTimeout(r, 25))
  }
}