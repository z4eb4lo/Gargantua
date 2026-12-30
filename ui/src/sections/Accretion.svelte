<script lang="ts">
  import { onMount } from 'svelte'
  import { fade } from 'svelte/transition'
  import { director } from '../lib/director'
  import { clock, count, day, files, num, size, span, split, trail } from '../lib/format'
  import { eat } from '../lib/holds'
  import { app, rankOf } from '../lib/state.svelte'
  import { sound } from '../lib/sound'
  import Digits from '../parts/Digits.svelte'
  import HoldButton from '../parts/HoldButton.svelte'
  import Row from '../parts/Finding.svelte'

  const GROUPS = [
    { method: 'delete', name: 'Удалить сразу', note: 'Кэши и скачанные установщики. Удаление необратимо, файлы можно будет загрузить заново.' },
    { method: 'quarantine', name: 'На орбите', note: 'Перенесу в карантин на том же диске. Файлы останутся там, пока вы не вернёте или не удалите их.' },
    { method: 'squeeze', name: 'Сжать, не удаляя', note: 'Файлы останутся на месте и будут открываться как раньше, только займут меньше.' },
    { method: 'advice', name: 'Далёкие', note: 'Большие и давно забытые. Сам не трогаю, решать вам.' },
  ] as const
  const groups = $derived(GROUPS.map(g => {
    const list = (app.reviewing ? app.selection : app.scan?.findings ?? []).filter(f => f.method === g.method && (app.job !== 'devour' || app.courses.has(f.id)))
    return { ...g, list, all: list.reduce((s, f) => s + f.gain, 0), mine: list.reduce((s, f) => s + (app.picked.has(f.id) ? f.gain : 0), 0) }
  }).filter(g => g.list.length))
  const total = $derived(groups.reduce((s, g) => s + g.all, 0)), edible = $derived(groups.reduce((s, g) => s + (g.method === 'advice' ? 0 : g.all), 0))
  const gain = $derived(split(app.gain))
  const removing = $derived(app.deletions.reduce((sum, f) => sum + f.files, 0))
  const parts = $derived.by(() => {
    const by = (m: string) => app.selection.filter(f => f.method === m).reduce((s, f) => s + f.gain, 0)
    return ([[by('delete'), 'удалить навсегда'], [by('quarantine'), 'в карантин'], [by('squeeze'), 'сэкономить сжатием']] as const)
      .filter(([bytes]) => bytes > 0).map(([bytes, action]) => `${action}: ${size(bytes)}`).join(' · ')
  })
  const mode = $derived(app.job === 'scan' ? 'scan' : app.flying ? 'none' : app.meal ? 'meal' : app.scan ? 'list' : 'ask')

  function toggleGroup(g: (typeof groups)[number]) {
    const to = g.list.some(f => !app.picked.has(f.id))
    for (const f of g.list) app.toggle(f, to)
    sound.tap(to)
  }

  // Нить от строки списка к телу на орбите.
  let line: SVGPathElement, halo: SVGCircleElement, tag: HTMLElement
  let list: HTMLElement | undefined = $state()
  let warning = $state<HTMLElement>(), check = $state<HTMLButtonElement>()
  let reviewing = false, previousTop = 0
  $effect(() => {
    if (app.reviewing === reviewing) return
    reviewing = app.reviewing
    if (reviewing) {
      if (list) { previousTop = list.scrollTop; list.scrollTop = 0 }
      warning?.focus()
    } else if (app.section === 'accretion' && !app.job) {
      if (list) list.scrollTop = previousTop
      check?.focus()
    }
  })
  const tagged = $derived(app.scan?.findings.find(f => f.id === app.hovered))
  onMount(() => director.onframe((_, spots) => {
    if (!line) return
    const spot = app.hovered && mode === 'list' && !app.job ? spots.find(s => s.id === app.hovered) : undefined
    const on = spot && spot.alpha > 0.4
    line.style.opacity = halo.style.opacity = on ? '1' : '0'
    tag.style.opacity = on && app.pointed ? '1' : '0'
    if (!on) return
    const r = Math.max(9, spot.r * 1.12 + 5)
    halo.setAttribute('cx', spot.x.toFixed(1)); halo.setAttribute('cy', spot.y.toFixed(1)); halo.setAttribute('r', r.toFixed(1))
    const row = list?.querySelector(`[data-id="${app.hovered}"]`)?.getBoundingClientRect(), box = list?.getBoundingClientRect()
    if (row && box && row.bottom > box.top && row.top < box.bottom) {
      const x = row.left - 18, y = Math.min(box.bottom, Math.max(box.top, row.top + 29)), dx = x - 46 - spot.x, dy = y - spot.y, d = Math.hypot(dx, dy) || 1
      line.setAttribute('d', `M${x} ${y}h-46L${(spot.x + dx / d * r).toFixed(1)} ${(spot.y + dy / d * r).toFixed(1)}`)
    } else line.setAttribute('d', '')
    const flip = spot.x < 240
    tag.style.translate = `${(spot.x + (flip ? r + 12 : -r - 12)).toFixed(1)}px ${spot.y.toFixed(1)}px`
    tag.dataset.flip = String(flip)
  }))

  // Лента едет за тем, что сейчас падает, если человек сам её не листает.
  const falling = $derived(app.job === 'devour' ? app.devourStep?.findingId : undefined)
  $effect(() => { if (falling && list && !app.calm && !list.matches(':hover')) list.querySelector(`[data-id="${falling}"]`)?.scrollIntoView({ block: 'center', behavior: 'smooth' }) })

  const RANKS = ['Голубая комета', 'Лиловая комета', 'Золотая комета']
  const skipped = $derived((app.meal?.outcomes ?? []).filter(o => o.skippedCount))
  const misses = $derived(skipped.reduce((sum, o) => sum + o.skippedCount, 0))
  const reasons = $derived(skipped.flatMap(o => o.skipped))
</script>

{#snippet exclusions()}
  {#if app.settings.ignored.length}
    <div class="excluded">
      <span>{count(app.settings.ignored.length, 'исключение', 'исключения', 'исключений')}. {app.preview ? 'Режим просмотра' : 'Удерживайте, чтобы сбросить'}</span>
      <HoldButton text="Вернуть всё в поиск" target={app.settings.ignored} disabled={app.preview || !!app.job || !app.visible || app.section !== 'accretion' || app.reviewing} done={() => app.forgive()} />
    </div>
  {/if}
{/snippet}

<section>
  <svg class="thread" aria-hidden="true"><path bind:this={line} /><circle bind:this={halo} /></svg>
  <div class="tag" bind:this={tag} aria-hidden="true">{#if tagged}<span>{tagged.title}</span><b>{size(tagged.gain)}</b>{/if}</div>

  {#if mode === 'ask'}
    <div class="intro">
      <h1 class="rise">У каждой находки есть причина.</h1>
      <p class="rise" style:--i={2}>Прочитаю оглавления дисков, найду копии и оценю, что можно сжать. Для каждой находки покажу, что с ней произойдёт. До вашего подтверждения файлы останутся на месте.</p>
      {@render exclusions()}
    </div>
  {:else if mode === 'scan'}
    {const s = $derived(app.scanStep)}
    <div class="scan" in:fade={{ duration: 500, delay: 300 }}>
      <h2>{s?.stage}</h2>
      <p class="mono"><Digits value={files(s?.files ?? 0)} />{#if app.found.length}, проверяю находки: {num(app.found.length)}{/if}</p>
      <div class="tracks">
        {#each app.drives as d (d.letter)}<div><b>{d.letter}</b><i><u style:scale="{s?.drives[d.letter] ?? 0} 1"></u></i></div>{/each}
      </div>
      <button class="link" onclick={() => app.stop()}>Остановить</button>
    </div>
  {:else if mode === 'list'}
    <div class="panel" in:fade={{ duration: 500, delay: 260 }}>
      <div class="top">
        {#if app.job === 'devour'}
          {const step = $derived(app.devourStep)}
          <div class="sum"><b class="thin"><Digits value={split(app.eaten).n} /></b><span>{split(app.eaten).unit}<br><small>обработано из {size(app.gain)}</small></span></div>
          <p class="path mono" aria-live="off">{step?.stage ?? 'Начинаю'}{#if step?.path}<br>{trail(step.path, 60)}{/if}</p>
        {:else if app.reviewing}
          <div class="review">
            <button class="link" onclick={() => app.cancelReview()}>Изменить выбор</button>
            <h1 tabindex="-1" bind:this={warning} aria-describedby="actions">Удалить навсегда?</h1>
            <p>Безвозвратно: {files(removing)}. Проверьте действия для каждой группы.</p>
          </div>
        {:else}
          <div class="sum"><b class="thin"><Digits value={gain.n} /></b><span>{gain.unit}<br><small>выбрано из {size(edible)}</small></span></div>
          <div class="bars" aria-hidden="true">
            {#each groups as g (g.method)}<button tabindex="-1" class={g.method} style:flex-grow={Math.max(g.all, total * 0.03)} title="{g.name}: {size(g.all)}" onclick={() => list?.querySelector(`#g-${g.method}`)?.scrollIntoView({ behavior: app.calm ? 'instant' : 'smooth' })}><i style:scale="{g.all ? g.mine / g.all : 0} 1"></i></button>{/each}
          </div>
        {/if}
      </div>

      <div class="scroll fade" bind:this={list} onscroll={() => { app.hovered = null }}>
        {#each groups as g (g.method)}
          <div class="group" id="g-{g.method}">
            <div class="cap"><h2>{app.reviewing && g.method === 'quarantine' ? 'Перенести в карантин' : g.name}</h2><span>{size(g.all)}</span>{#if g.method !== 'advice' && !app.job && !app.reviewing}<button class="link" onclick={() => toggleGroup(g)}>{g.list.some(f => !app.picked.has(f.id)) ? 'выбрать всё' : 'снять всё'}</button>{/if}</div>
            <p>{g.note}</p>
            <ul>{#each g.list as f (f.id)}<Row {f} />{/each}</ul>
          </div>
        {:else}
          <div class="group"><div class="cap"><h2>Чисто</h2></div><p>Ничего стоящего не нашлось.</p></div>
        {/each}
        {#if !app.reviewing}<button class="link again" disabled={!app.canScan} onclick={() => app.startScan()}>Искать заново</button>{/if}
        {#if !app.reviewing && app.job !== 'devour'}{@render exclusions()}{/if}
      </div>

      <div class="foot">
        {#if app.job === 'devour'}
          <button class="pill wide" onclick={() => app.stop()}>Остановиться на этом</button>
        {:else}
          {#if app.needsReview && !app.preview}
            <button class="eat" disabled={!app.canClean} bind:this={check} aria-describedby="actions" onclick={() => app.review()}>Проверить выбор</button>
          {:else}
            <button class={['eat', { danger: app.reviewing }]} disabled={!app.canClean} aria-describedby="actions" {@attach eat.on}>
              <i style:scale="{eat.share} 1"></i>
              <span>{app.preview ? 'Режим просмотра' : app.reviewing ? 'Держите, чтобы удалить навсегда' : app.gain ? `Держите, чтобы поглотить ${gain.n} ${gain.unit}` : 'Отметьте, что поглотить'}</span>
            </button>
          {/if}
          <p class="mono" id="actions">{app.quasar.game ? 'Перед поиском или очисткой закройте игру' : app.quarantineIncomplete ? 'Очистка приостановлена: проверьте опись карантина' : parts || '\u00a0'}</p>
        {/if}
      </div>
    </div>
  {:else if mode === 'meal' && app.meal}
    {const m = $derived(app.meal)}
    {const processed = $derived(m.outcomes.reduce((sum, o) => sum + o.files, 0))}
    {const deleted = $derived(m.outcomes.reduce((sum, o) => sum + (o.method === 'delete' ? o.bytes : 0), 0))}
    {const transferred = $derived(m.held > 0 || m.outcomes.some(o => o.quarantineId))}
    {const changed = $derived(m.eaten > 0 || processed > 0 || transferred)}
    {const noSavings = $derived(!changed && !misses && m.outcomes.some(o => o.method === 'squeeze'))}
    <div class="meal">
      <div>
        {#if m.at}<div class="when mono">Итог очистки · {day(m.at)}, {clock(m.at)}</div>{/if}
        <h1 class="rise">{m.eaten > 0 ? RANKS[rankOf(m.eaten)] : changed || noSavings ? 'Обработка завершена' : 'Файлы не обработаны'}.</h1>
        <p class="rise" style:--i={1}>
          {#if changed}
            {#if deleted}Удалено: {size(deleted)}. {:else if m.eaten > m.held && !app.squeezed}Обработано: {size(m.eaten)}. {/if}
            {#if app.squeezed}Сжатие сэкономило {size(app.squeezed)}. {/if}
          {:else if misses}
            {reasons.length ? 'Проверьте причины пропусков перед повторным поиском.' : 'Причины пропусков не сохранены.'}
          {:else if noSavings}
            Сжатие не дало экономии.
          {/if}
          {#if !m.drives.length}Не удалось сравнить свободное место до и после очистки.
          {:else if m.freed > 0 && !changed}Свободного места стало на {size(m.freed)} больше. Windows учитывает и работу других программ.
          {:else if m.freed > 0 && transferred && m.eaten === m.held}По данным Windows, свободного места стало на {size(m.freed)} больше. Сам перенос места не освобождает.
          {:else if m.freed > 0}По данным Windows, на дисках прибавилось {size(m.freed)}{m.seconds < 5 ? '' : ` за ${span(m.seconds)}`}.
          {:else if m.freed < 0}Свободного места стало на {size(-m.freed)} меньше. Windows учитывает записи всех программ.
          {:else}За время очистки свободное место не изменилось.{/if}
          {#if transferred}
            {' '}Перенесено в карантин: {size(m.held)}.
            {#if app.quarantineIncomplete}Часть описей сейчас недоступна.
            {:else if app.interrupted}Сейчас по описи: {size(app.held)}. Проверьте незавершённые операции.
            {:else}Всего в карантине сейчас: {size(app.held)}.{/if}
          {/if}
        </p>
        <div class="acts rise" style:--i={3}>
          <button class="pill" onclick={() => { app.meal = null }}>К списку</button>
          {#if transferred && (app.batches.length || app.quarantineIncomplete)}<button class="link" onclick={() => { app.meal = null; app.go('hawking') }}>Открыть карантин</button>{/if}
        </div>
      </div>
      <ul class="drives">
        {#each m.drives as d, i (d.letter)}
          {const delta = $derived(d.after - d.before)}
          <li class="rise" style:--i={2 + i} style:--was={1 - d.before / d.total} style:--now={1 - d.after / d.total}>
            <b>{d.letter}</b><span class="track"><i></i></span>
            <span class="mono">
              {#if delta && size(d.before) === size(d.after)}
                <em>{size(d.after)}</em> ({delta > 0 ? '+' : '−'}{size(delta)})
              {:else}
                {size(d.before)} → <em>{size(d.after)}</em>
              {/if}
            </span>
          </li>
        {/each}
        {#if processed > 0}<li class="left rise mono" style:--i={6}>Обработано: {files(processed)}</li>{/if}
        {#if skipped.length}
          <li class="left rise mono" style:--i={6}>
            <details>
              <summary>Пропущено: {count(misses, 'объект', 'объекта', 'объектов')}</summary>
              <!-- svelte-ignore a11y_no_noninteractive_tabindex (Длинный список прокручивается клавишами после Tab.) -->
              <div class="scroll reasons" role="region" aria-label="Причины пропусков" tabindex="0">
                {#if reasons.length < misses}Показано {num(reasons.length)} из {num(misses)}.{/if}
                {#each reasons as s}<p>{s.path}<br><small>{s.reason}</small></p>{/each}
              </div>
            </details>
          </li>
        {/if}
      </ul>
    </div>
  {/if}
</section>

<style>
  section { position: absolute; inset: 0; pointer-events: none; }
  h1 { font-size: clamp(30px, 2.7vw, 54px); font-weight: 230; line-height: 1.08; letter-spacing: -.03em; }
  h2 { font-size: 20px; font-weight: 400; letter-spacing: -.012em; }

  .thread { position: absolute; inset: 0; width: 100%; height: 100%; }
  .thread path, .thread circle { fill: none; stroke: var(--accent); stroke-width: 1.2; opacity: 0; transition: opacity .18s; }
  .tag { position: absolute; left: 0; top: 0; opacity: 0; transition: opacity .18s; }
  .tag span, .tag b { position: absolute; right: 0; white-space: nowrap; text-shadow: 0 0 12px #000, 0 0 4px #000; }
  .tag span { bottom: 1px; font-size: 14px; max-width: 280px; overflow: hidden; text-overflow: ellipsis; }
  .tag b { top: 1px; font: 400 12.5px var(--mono); color: var(--accent); }
  .tag:global([data-flip='true']) span, .tag:global([data-flip='true']) b { right: auto; left: 0; }

  .intro { position: absolute; left: var(--edge); bottom: 56px; width: min(42vw, 680px); }
  .intro p { margin-top: 18px; max-width: 58ch; color: var(--soft); }

  .scan { position: absolute; left: 50%; bottom: 54px; translate: -50% 0; width: min(560px, 70vw); text-align: center; }
  .scan h2 { font-size: 24px; font-weight: 300; }
  .scan p { color: var(--soft); margin: 8px 0 22px; }
  .tracks { display: grid; grid-auto-flow: column; grid-auto-columns: 1fr; gap: 26px; margin-bottom: 20px; }
  .tracks div { display: flex; align-items: center; gap: 12px; }
  .tracks b { font: 400 12.5px var(--mono); color: var(--soft); }
  .tracks i { flex: 1; height: 2px; background: rgb(244 239 230 / .16); border-radius: 2px; }
  .tracks u { display: block; height: 100%; background: var(--accent); transform-origin: left; box-shadow: 0 0 12px var(--accent); transition: scale .3s linear; border-radius: 2px; }
  .scan button { pointer-events: auto; }

  .top { padding: 20px 0 12px; }
  .review .link { min-height: 32px; font-size: 14px; }
  .review h1 { margin: 8px 0; font-size: clamp(30px, 2.45vw, 46px); }
  .review p { color: var(--soft); }
  .sum { display: flex; align-items: flex-end; gap: 14px; }
  .sum b { font-size: clamp(64px, 5.2vw, 96px); font-weight: 170; margin-left: -.07em; }
  .sum span { font-size: 21px; font-weight: 300; line-height: 1.25; padding-bottom: 4px; }
  .sum small { font-size: 14px; font-weight: 400; color: var(--soft); }
  .path { color: var(--soft); margin-top: 16px; min-height: 40px; }
  .bars { display: flex; gap: 3px; margin-top: 18px; height: 16px; align-items: center; }
  .bars button { flex: 1 1 0; height: 16px; display: flex; align-items: center; position: relative; }
  .bars button::before, .bars i { content: ''; position: absolute; left: 0; right: 0; height: 3px; border-radius: 3px; background: rgb(244 239 230 / .20); transition: height .2s; }
  .bars i { background: var(--ember); transform-origin: left; transition: scale .6s var(--ease), height .2s; }
  .bars button:hover::before, .bars button:hover i { height: 6px; }
  .bars .advice::before { background: repeating-linear-gradient(to right, rgb(244 239 230 / .28) 0 3px, transparent 3px 7px); }

  .panel .scroll { margin: 0 calc(var(--edge) * -1 + 10px) 0 -20px; padding: 8px calc(var(--edge) - 16px) 24px 20px; }
  .group { padding-top: 16px; }
  .group + .group { margin-top: 18px; }
  .cap { display: flex; align-items: baseline; gap: 12px; }
  .cap span { color: var(--faint); font-size: 14px; }
  .cap .link { margin-left: auto; font-size: 13px; }
  .group > p { color: var(--faint); font-size: 13.5px; max-width: 58ch; margin: 3px 0 8px; }
  .again { display: inline-block; margin: 26px 0 8px; font-size: 14px; }
  .excluded { display: flex; align-items: center; gap: 18px; padding: 18px 0; color: var(--soft); font-size: 14px; pointer-events: auto; }
  .excluded span { flex: 1; text-wrap: pretty; }

  .foot { padding: 14px 0 26px; }
  .foot p { color: var(--soft); font-size: 12px; text-align: center; margin-top: 11px; }
  .eat { position: relative; width: 100%; height: 60px; border-radius: 30px; overflow: hidden; display: grid; place-items: center; text-align: center; font-size: 16px; font-weight: 500; color: #140a02; background: var(--ember); transition: box-shadow .4s, opacity .3s, scale .3s; touch-action: none; }
  .eat i { position: absolute; inset: 0; background: #fff3df; transform-origin: left; }
  .eat span { position: relative; }
  .eat:hover:not(:disabled) { box-shadow: 0 0 46px rgb(255 154 60 / .45); }
  .eat.danger { background: var(--danger); }
  .eat.danger:hover:not(:disabled) { box-shadow: 0 0 46px rgb(255 107 98 / .42); }
  .eat:active:not(:disabled) { scale: .985; }
  .eat:disabled { background: transparent; color: var(--faint); box-shadow: inset 0 0 0 1px var(--line); font-weight: 400; }
  .wide { width: 100%; height: 60px; border-radius: 30px; font-size: 15px; }

  .meal { position: absolute; inset: auto var(--edge) 48px; display: grid; grid-template-columns: 1fr minmax(380px, 40%); gap: 60px; align-items: end; }
  .meal p { color: var(--soft); margin-top: 14px; max-width: 52ch; }
  .when { margin-bottom: 12px; color: var(--soft); }
  .meal::before { content: ''; position: absolute; inset: -120px calc(var(--edge) * -1) -48px; z-index: -1; background: linear-gradient(to top, rgb(5 5 6 / .9), rgb(5 5 6 / .6) 55%, transparent); }
  .meal button, .meal details { pointer-events: auto; }
  .acts { display: flex; align-items: center; gap: 24px; margin-top: 26px; }
  .drives { position: relative; display: grid; gap: 12px; min-width: 0; }
  .drives::before { content: ''; position: absolute; inset: -42px calc(-1 * var(--edge)) -48px -42px; z-index: -1; background: linear-gradient(to right, transparent, var(--veil) 42px); mask-image: linear-gradient(to bottom, transparent, #000 42px); }
  .drives li { display: grid; grid-template-columns: 20px 1fr 190px; gap: 14px; align-items: center; }
  .drives b { font-weight: 300; font-size: 20px; }
  .track { position: relative; height: 3px; background: rgb(244 239 230 / .15); border-radius: 3px; }
  .track::before, .track i { content: ''; position: absolute; inset: 0; border-radius: 3px; transform-origin: left; }
  .track::before { background: color-mix(in srgb, var(--ember) 70%, transparent); scale: var(--was) 1; animation: burn 2.6s ease 1.2s forwards; }
  .track i { background: var(--paper); scale: var(--now) 1; }
  @keyframes burn { to { opacity: .28; } }
  .drives .mono { text-align: right; color: var(--soft); }
  .drives em { font-style: normal; color: var(--paper); }
  .drives .left { display: block; min-width: 0; }
  .reasons { max-height: min(21vh, 300px); text-align: left; padding: 8px; overflow-wrap: anywhere; user-select: text; }
  .reasons p { max-width: none; margin-top: 8px; font-size: 12px; }
  .reasons small { font: 380 14px/1.5 var(--sans); color: var(--paper); }
  summary { padding: 12px 0; min-height: 44px; cursor: pointer; }
  summary:hover, details[open] summary { color: var(--accent); }
</style>
