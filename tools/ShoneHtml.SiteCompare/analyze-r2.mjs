// 修复后(r2) Jaunt 全站分析：三维度 + 新多媒体指标 + 与修复前(r1)/WebView 对比，找遗留问题。
import fs from 'node:fs';
const [results = 'results-jaunt-r2-2026-12-21.json', recheck = 'results-jaunt-r2-recheck.json', output = 'analysis-r2.json'] = process.argv.slice(2);
const load = f => JSON.parse(fs.readFileSync(f, 'utf8'));
const r2 = load(results);
const rc = load(recheck);
const r1 = load('results-jaunt-2026-12-21.json');
const r1rc = load('results-jaunt-2026-12-21-recheck.json');
const wv = load('results-webview-2026-12-21.json');

// 仅用真正得到页面的复核替换未测行，保留原始判定、失败原因。
const m2 = new Map(r2.map(r => [r.Key, { ...r }]));
for (const r of rc) {
  const p = m2.get(r.Key);
  if (p && ['TIMEOUT', 'CRASH', 'HANG'].includes(p.Verdict) && (r.MediaDomMeasured ?? r.Layout))
    m2.set(r.Key, { ...r, Rechecked: true, BeforeRecheck: { Verdict: p.Verdict, Status: p.Status } });
}
const m1 = new Map(r1.map(r => [r.Key, { ...r }]));
for (const r of r1rc) { const p = m1.get(r.Key); if (p && p.Verdict === 'TIMEOUT' && r.Verdict !== 'TIMEOUT') m1.set(r.Key, { ...r }); }
const wm = new Map(wv.map(r => [r.Key, r]));

const sum = (a, f) => a.reduce((s, x) => s + (f(x) || 0), 0);
const num = v => Number(v || 0);
const nm = '未测';
const fields = (...values) => values.map(v => v ?? nm).join('/');
const domMeasured = r => r.MediaDomMeasured ?? (r.Layout === true || r.DomNodes > 0);
const visualsMeasured = r => r.VisualMetricsMeasured ?? r.Layout === true;

console.log('===== 修复后判定 =====');
const d = {}; for (const r of m2.values()) d[r.Verdict] = (d[r.Verdict] || 0) + 1;
console.log(JSON.stringify(d));

console.log('\n===== 维度1：文字布局排版（r2 vs r1 vs WebView）=====');
console.log('站点\tr2判定\t绘制项\t文本字符\tr1文本\tWV文本\t覆盖率');
for (const [k, r] of m2) {
  const w = wm.get(k) || {}, o = m1.get(k) || {};
  const shown = visualsMeasured(r);
  const cov = shown && num(w.bodyText) ? (num(r.TextChars) / num(w.bodyText) * 100).toFixed(0) + '%' : nm;
  console.log([r.Name, r.Verdict, shown ? r.LayoutItems : nm, shown ? r.TextChars : nm,
    visualsMeasured(o) ? (o.TextChars ?? nm) : nm, w.bodyText ?? nm, cov].join('\t'));
}

console.log('\n===== 维度2：JS 错误签名（r2 全量）=====');
const agg = {};
for (const r of m2.values()) for (const [sig, n] of Object.entries(r.ScriptErrorGroups || {})) {
  if (!agg[sig]) agg[sig] = { n: 0, sites: new Set() }; agg[sig].n += n; agg[sig].sites.add(r.Name);
}
console.log('总错误:', sum([...m2.values()], r => num(r.ScriptErrors)), '预算:', sum([...m2.values()], r => num(r.ScriptBudgetExceeded)));
for (const [sig, v] of Object.entries(agg).sort((a,b)=>b[1].n-a[1].n)) console.log(`${v.n}x [${[...v.sites].join(',')}] ${sig.slice(0,100)}`);

console.log('\n===== 维度3：多媒体动画（r2 新指标）=====');
console.log('站点\t判定/HTTP\tframes/virtualMs(最低目标)\twallSettleMs/pendingRaf\timg解码/总数\tdeferred/最上方盒顶\tSVG绘制/可见/运行中/未解析use/SMIL标签\tCSS动画\tWAAPI\tRaf回调\tCanvas候选/比较帧/变化帧/比较样本/变更像素\tJaunt video DOM/初始解析/非初始/初始脚本结束时已存在\tposter属性/已尝试/解码/绘制\t真实帧ready/painted\tWebView video DOM');
for (const [k, r] of m2) {
  const dom = domMeasured(r), vis = visualsMeasured(r), compared = (r.CanvasFramesCompared ?? 0) > 0;
  const time = r.FrameTimeMs == null ? null : `${Math.round(r.FrameTimeMs)}${r.MinimumVirtualFrameTimeReached === false ? '（未达目标）' : ''}`;
  const w = wm.get(k);
  console.log([r.Name, fields(r.Verdict, r.HttpStatus || null), vis ? fields(r.FramesAdvanced, time) : nm,
    vis ? fields(r.SettleMs == null ? null : Math.round(r.SettleMs), r.PendingRaf) : nm,
    dom ? fields(r.ImgDecoded, r.ImgCount) : nm, dom ? fields(r.ImgDeferred, r.FirstDeferredImageBoxTop?.toFixed(1)) : nm,
    vis ? fields(r.SvgInlinePainted, r.SvgInlineVisible, r.SvgInlineAnimated, r.SvgUnresolvedUses, r.SvgSmilElements) : nm,
    vis ? (r.CssAnimations ?? nm) : nm, vis ? (r.WaapiAnimations ?? nm) : nm, vis ? (r.RafCallbacks ?? nm) : nm,
    dom ? fields(r.CanvasCandidates ?? r.CanvasCount, r.CanvasFramesCompared, compared ? r.CanvasFramesChanged : null,
      r.CanvasComparableSamples, compared ? r.CanvasChangedPixels : null) : nm,
    dom ? fields(r.VideoCount, r.InitialParserVideos, r.NonInitialVideos, r.VideosPresentAtInitialScriptLoad) : nm,
    dom ? fields(r.PostersWithAttribute, r.PosterRequestAttempts, r.PostersDecoded, vis ? r.PostersPainted : null) : nm,
    dom ? (r.VideoPlaybackMeasurement ?? fields(r.VideoFramesReady, vis ? r.VideoFramesPainted : null)) : nm, w?.videoCount ?? nm].join('\t'));
}

console.log('\n===== 遗留问题自动检测 =====');
// 懒加载退化：r1图片解码多，r2骤降
console.log('[图片解码退化] r2<r1一半且r1>=20:', [...m2.values()].filter(r => {
  const o = m1.get(r.Key); return domMeasured(r) && num(o?.ImgDecoded) >= 20 && num(r.ImgDecoded) < num(o.ImgDecoded)/2;
}).map(r=>`${r.Name}(${m1.get(r.Key).ImgDecoded}->${r.ImgDecoded},deferred=${r.ImgDeferred})`).join('、') || '无');
// 可能符合离屏延迟策略；单凭计数无法判定卡住。
console.log('[均未解码但有延迟图] deferred>0且decode=0:', [...m2.values()].filter(r=>num(r.ImgDeferred)>0 && num(r.ImgDecoded)===0).map(r=>`${r.Name}(${r.ImgDeferred})`).join('、') || '无');
// SVG未解析use
console.log('[SVG use未解析] SvgUnresolvedUses>0:', [...m2.values()].filter(r=>num(r.SvgUnresolvedUses)>0).map(r=>`${r.Name}(${r.SvgUnresolvedUses})`).join('、') || '无');
// 空壳/RESTRICTED/TIMEOUT
console.log('[仍空壳/受限/超时]:', [...m2.values()].filter(r=>['EMPTY','RESTRICTED','TIMEOUT','BROKEN','NOLAYOUT'].includes(r.Verdict)).map(r=>`${r.Name}(${r.Verdict},items=${r.LayoutItems})`).join('、') || '无');
// text覆盖率<50
console.log('[文本覆盖<50%]:', [...m2.values()].filter(r=>{const w=wm.get(r.Key);return visualsMeasured(r) && num(w?.bodyText)>=100 && num(r.TextChars)/num(w.bodyText)<0.5;}).map(r=>`${r.Name}`).join('、') || '无');
// canvas 有帧变化(动画)
console.log('[Canvas动画生效] CanvasFramesChanged>0:', [...m2.values()].filter(r=>num(r.CanvasFramesChanged)>0).map(r=>`${r.Name}(${r.CanvasFramesChanged})`).join('、') || '无');
// WAAPI/CSS动画落地
console.log('[WAAPI动画>0]:', [...m2.values()].filter(r=>num(r.WaapiAnimations)>0).map(r=>`${r.Name}(${r.WaapiAnimations})`).join('、') || '无');
console.log('[CSS动画>0]:', [...m2.values()].filter(r=>num(r.CssAnimations)>0).map(r=>`${r.Name}(${r.CssAnimations})`).join('、') || '无');
console.log('[SVG动画>0]:', [...m2.values()].filter(r=>num(r.SvgInlineAnimated)>0).map(r=>`${r.Name}(${r.SvgInlineAnimated})`).join('、') || '无');
console.log('[Video海报绘制>0]:', [...m2.values()].filter(r=>num(r.PostersPainted)>0).map(r=>`${r.Name}(${r.PostersPainted})`).join('、') || '无');

fs.writeFileSync(output, JSON.stringify([...m2.values()], null, 2), 'utf8');
