/** Не перехватывать системные сочетания, набор текста и клавиши, которые уже обработал элемент. */
export const plainKey = (e: KeyboardEvent) =>
  !e.defaultPrevented && !e.isComposing && !e.ctrlKey && !e.metaKey && !e.altKey && !e.shiftKey
