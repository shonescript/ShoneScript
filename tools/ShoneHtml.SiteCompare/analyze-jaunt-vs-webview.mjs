// 对比 Jaunt(ShoneHtml 无头布局) 与 WebView(Edge/Chromium) 同口径数据，产出三类问题归纳。
// 用法: node analyze-jaunt-vs-webview.mjs [jaunt.json] [webview.json] [recheck.json]
import fs from 'node:fs';

const jaPath = process.argv[2] || 'results-jaunt-2026-12-21.json';
const wvPath = process.argv[3] || 'results-webview-2026-12-21.json';
const rcPath = process.argv[4];

const ja = JSON.parse(fs.readFileSync(jaPath, 'utf8'));
const wv = JSON.parse(fs.readFileSync(wvPath, 'utf8'));
let rc = [];
if (rcPath && fs.existsSync(rcPath)) rc = JSON.parse(fs.readFileSync(rcPath, 'utf8'));

// 合并复核：Jaunt 首轮 TIMEOUT 站若复核拿到数据则替换。
const jaMap = new Map(ja.map(r => [r.Key, { ...r }]));
for (const r of rc) {
  const prev = jaMap.get(r.Key);
  if (!prev) continue;
  if (prev.Verdict === 'TIMEOUT' && r.Verdict !== 'TIMEOUT') {
    jaMap.set(r.Key, { ...r, RecheckedFromTimeout: true, FirstVerdict: 'TIMEOUT' });
  }
}
const jaMerged = [...jaMap.values()];
const wvMap = new Map(wv.map(r => [r.Key, r]));

const byKey = (arr) => new Map(arr.map(r => [r.Key, r]));
const jm = byKey(jaMerged);
const wm = byKey(wv);

const order = wv.map(r => r.Key);
const rows = [];
for (const key of order) {
  const j = jm.get(key) || {};
  const w = wm.get(key) || {};
  const textRatio = w.bodyText > 0 ? (j.TextChars || 0) / w.bodyText : 0;
  const imgRatio = w.imgDecoded > 0 ? (j.ImgDecoded || 0) / w.imgDecoded : (j.ImgDecoded === 0 && w.imgDecoded === 0 ? 1 : 0);
  rows.push({
    key,
    name: w.Name || j.Name || key,
    jaVerdict: j.Verdict || '-',
    jaLayout: j.LayoutItems || 0,
    jaTextChars: j.TextChars || 0,
    jaImgDecoded: j.ImgDecoded || 0,
    jaImgCount: j.ImgCount || 0,
    jaSvgPainted: j.SvgInlinePainted || 0,
    jaCanvasPainted: j.CanvasPainted || 0,
    jaVideo: j.VideoCount || 0,
    jaScriptErr: j.ScriptErrors || 0,
    jaBudgetErr: j.ScriptBudgetExceeded || 0,
    wvVerdict: w.verdict || '-',
    wvDom: w.domNodes || 0,
    wvText: w.bodyText || 0,
    wvImgDecoded: w.imgDecoded || 0,
    wvImgCount: w.imgCount || 0,
    wvSvg: w.svgInline || 0,
    wvSvgGeom: w.svgWithGeometry || 0,
    wvCanvasPainted: w.canvasPainted || 0,
    wvVideo: w.videoCount || 0,
    wvAnim: w.animations || 0,
    wvJsErr: w.jsErrorCount || 0,
    textRatio,
    imgRatio,
    rechecked: !!j.RecheckedFromTimeout,
  });
}

const pad = (v, n) => String(v).padStart(n);
const pct = (v) => `${(v * 100).toFixed(0)}%`;

// ---------- 表1：文字/布局排版 ----------
console.log('===== 维度1：文字布局排版（Jaunt vs WebView）=====');
console.log('站点\tJa判定\tJa绘制项\tJa文本字符\tWV文本字符\t文本覆盖率\tJa层高\tWV页高\tJaDOM\tWVDOM');
for (const r of rows) {
  const j = jm.get(r.key) || {};
  const w = wm.get(r.key) || {};
  console.log([r.name, r.jaVerdict, r.jaLayout, r.jaTextChars, r.wvText, pct(r.textRatio),
    (j.LayoutHeight||0).toFixed(0), w.scrollHeight||0, w.domNodes||0, j.DomNodes||0].join('\t'));
}

// ---------- 表2：JavaScript 解析运行 ----------
console.log('\n===== 维度2：JavaScript 解析运行（Jaunt vs WebView）=====');
console.log('站点\tJa脚本错误\t其中预算\tJa错误签名\tWV-jsErr\tWV-consoleErr');
for (const r of rows) {
  const j = jm.get(r.key) || {};
  const w = wm.get(r.key) || {};
  const sigs = Object.entries(j.ScriptErrorGroups || {}).map(([k,v]) => `${v}×${k.split(':')[0]}`).join(';').slice(0,120);
  console.log([r.name, r.jaScriptErr, r.jaBudgetErr, sigs, w.jsErrorCount||0, w.consoleErrorCount||0].join('\t'));
}

// ---------- 表3：多媒体动画 ----------
console.log('\n===== 维度3：多媒体动画（Jaunt vs WebView）=====');
console.log('站点\tJa-img解码\tWV-img解码\tJa-SVG绘制\tWV-SVG(几何)\tJa-canvas绘制\tWV-canvas绘制\tJa-video\tWV-video\tWV动画数');
for (const r of rows) {
  console.log([r.name, `${r.jaImgDecoded}/${r.jaImgCount}`, `${r.wvImgDecoded}/${r.wvImgCount}`,
    r.jaSvgPainted, `${r.wvSvg}(${r.wvSvgGeom})`, r.jaCanvasPainted, r.wvCanvasPainted,
    r.jaVideo, r.wvVideo, r.wvAnim].join('\t'));
}

// ---------- 汇总统计 ----------
console.log('\n===== 汇总 =====');
const timeoutRows = rows.filter(r => r.jaVerdict === 'TIMEOUT');
console.log('Jaunt 超时站:', timeoutRows.map(r=>r.name).join('、') || '无');
console.log('Jaunt 拿到布局的站:', rows.filter(r=>r.jaLayout>0).length, '/', rows.length);
console.log('文本覆盖 <50% 的站:', rows.filter(r=>r.textRatio<0.5 && r.wvText>0).map(r=>`${r.name}(${pct(r.textRatio)})`).join('、'));
console.log('图片解码明显落后(WV>=10且Ja/WV<0.5):', rows.filter(r=>r.wvImgDecoded>=10 && r.imgRatio<0.5).map(r=>`${r.name}(${r.jaImgDecoded}/${r.wvImgDecoded})`).join('、'));
console.log('Jaunt canvas有绘制的站:', rows.filter(r=>r.jaCanvasPainted>0).map(r=>r.name).join('、') || '无');
console.log('WV有内联SVG几何但Jaunt无绘制:', rows.filter(r=>r.wvSvgGeom>0 && r.jaSvgPainted===0).map(r=>`${r.name}(${r.wvSvgGeom})`).join('、'));
console.log('WV有动画(anim>0)的站:', rows.filter(r=>r.wvAnim>0).length);
console.log('Jaunt脚本错误合计:', rows.reduce((a,r)=>a+r.jaScriptErr,0), '其中预算:', rows.reduce((a,r)=>a+r.jaBudgetErr,0));

fs.writeFileSync('analysis-jaunt-vs-webview.json', JSON.stringify(rows, null, 2), 'utf8');
console.log('\nWrote analysis-jaunt-vs-webview.json');
