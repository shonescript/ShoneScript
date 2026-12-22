using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AngleSharp.Dom;
using AwAUI.UI;
using ShoneHtml;
using ShoneHtml.AwAUI;
using ShoneHtml.Layout;

namespace ShoneHtml.SiteCompare;

// Mirrors samples/ShoneHtml.AwAUI.Demo: HtmlBrowser(TrustedInProcess) + HtmlBrowserView(UseLayoutSurface=true)
// mounted in a headless AwAUI UIRoot, then measures DOM / CSS / SVG / Canvas outcomes per script engine.
internal static class Program
{
    private const int ViewportWidth = 1280;
    private const int ViewportHeight = 900;

    private static async Task<int> Main(string[] args)
    {
        Options options;
        try { options = Options.Parse(args); }
        catch (Exception error) when (error is ArgumentException or IOException or JsonException)
        {
            Console.Error.WriteLine(error.Message);
            Console.Error.WriteLine(Options.Usage);
            return 2;
        }

        if (options.Mode == "probe")
        {
            await RunProbeAsync(options);
            return 0;
        }
        if (options.Mode == "verify-verdict")
        {
            VerifyVerdict();
            Console.WriteLine("Verdict checks passed.");
            return 0;
        }

        if (options.Mode == "once")
        {
            // Single site+engine in a throwaway process; used by --isolate so a hung page
            // script cannot stall the rest of the matrix.
            var only = SiteCatalog.AllSites.FirstOrDefault(site => string.Equals(site.Key, options.Sites?[0], StringComparison.OrdinalIgnoreCase))
                       ?? throw new ArgumentException($"Unknown site key '{options.Sites?[0]}'.");
            var onlyEngine = EngineFromSwitch(options.Engine);
            var resolved = options.ForSite(only.Key);
            var single = await RunSiteAsync(only, onlyEngine, resolved);
            single.Budgets = resolved.Budgets;
            var singleJson = JsonSerializer.Serialize(new List<SiteMetrics> { single }, JsonContext.Default.ListSiteMetrics);
            if (options.Output is { Length: > 0 } singleOutput) File.WriteAllText(singleOutput, singleJson);
            else Console.WriteLine(singleJson);
            return 0;
        }

        var catalog = SiteCatalog.AllSites;
        var sites = options.Sites is { Count: > 0 } keys
            ? catalog.Where(site => keys.Contains(site.Key, StringComparer.OrdinalIgnoreCase)).ToArray()
            : catalog;
        if (sites.Length == 0)
        {
            Console.Error.WriteLine("No site matched --site filters.");
            return 2;
        }

        var engines = EnginesFor(options.Engine);

        var results = new List<SiteMetrics>();
        foreach (var site in sites)
        foreach (var engine in engines)
        {
            var siteOptions = options.ForSite(site.Key);
            Console.Write($"[{DateTime.Now:HH:mm:ss}] {site.Name} / {engine} ... ");
            SiteMetrics metrics;
            try
            {
                metrics = siteOptions.Isolate
                    ? await RunIsolatedWithBudgetRetryAsync(site, engine, siteOptions)
                    : await RunSiteAsync(site, engine, siteOptions);
            }
            catch (Exception error) { metrics = Failure(site, engine, error, Stopwatch.StartNew()); }
            metrics.Budgets ??= siteOptions.Budgets;
            results.Add(metrics);
            Console.WriteLine($"{metrics.Verdict} | http={metrics.HttpStatus} | dom={metrics.DomNodes} | " +
                              $"img={metrics.ImgDecoded}/{metrics.ImgCount} deferred={metrics.ImgDeferred} effective={metrics.ImgDecoded}/{metrics.ImgEffectiveCount} pending={metrics.ImgPending} | " +
                              $"frames={metrics.FramesAdvanced} virtualMs={metrics.FrameTimeMs:F0} wallSettleMs={metrics.SettleMs.GetValueOrDefault():F0} raf={metrics.RafCallbacks}/{metrics.PendingRaf} | " +
                              $"items={metrics.LayoutItems} | text={metrics.TextChars} | canvas={metrics.CanvasPainted}/{metrics.CanvasCount} | " +
                              $"inlineSvg(dom={metrics.SvgInline},boxes={metrics.SvgInlineRects},painted={metrics.SvgInlinePainted}) | " +
                              $"svgImg(decoded={metrics.SvgImageDecoded}/{metrics.SvgImageCount}) | " +
                              $"canvas(candidates={metrics.CanvasCandidates},samples={metrics.CanvasComparableSamples},changedPixels={metrics.CanvasChangedPixels}) | " +
                              $"video(dom={metrics.VideoCount},posterAttr={metrics.PostersWithAttribute},posterRequestAttempts={metrics.PosterRequestAttempts},posterDecoded={metrics.PostersDecoded},posterPainted={metrics.PostersPainted},frameReady={metrics.VideoFramesReady},framePainted={metrics.VideoFramesPainted}) | jsErr={metrics.ScriptErrors} " +
                              $"(nonBudget={metrics.ScriptNonBudgetErrors}, budget={metrics.ScriptBudgetExceeded}, site={metrics.SiteScriptErrors}) | " +
                              $"attempts={metrics.BudgetAttempts} | resFail={metrics.ResourceFailures} " +
                              $"(budget={metrics.ResourceBudgetFailures}, imageBudget={metrics.ImageBudgetFailures}) | " +
                              $"{metrics.ElapsedMs.ToString("F0", CultureInfo.InvariantCulture)}ms");
            // Persist after every row so an abandoned navigation cannot lose finished measurements.
            if (options.Output is { Length: > 0 } partial)
                File.WriteAllText(partial, JsonSerializer.Serialize(results, JsonContext.Default.ListSiteMetrics));
        }

        var json = JsonSerializer.Serialize(results, JsonContext.Default.ListSiteMetrics);
        if (options.Output is { Length: > 0 } output)
        {
            File.WriteAllText(output, json);
            Console.WriteLine($"Wrote {results.Count} rows to {output}");
        }
        else
        {
            Console.WriteLine(json);
        }
        return 0;
    }

    private static string EngineSwitch(JsEngineEnum engine) => engine switch
    {
        JsEngineEnum.ShoneJs => "shone",
        JsEngineEnum.Jaunt => "jaunt",
        _ => "v8"
    };

    private static JsEngineEnum EngineFromSwitch(string value) => value switch
    {
        "shone" => JsEngineEnum.ShoneJs,
        "jaunt" => JsEngineEnum.Jaunt,
        _ => JsEngineEnum.ClearScriptV8
    };

    private static JsEngineEnum[] EnginesFor(string selection) => selection switch
    {
        "v8" => [JsEngineEnum.ClearScriptV8],
        "shone" => [JsEngineEnum.ShoneJs],
        "jaunt" => [JsEngineEnum.Jaunt],
        "both" => [JsEngineEnum.ClearScriptV8, JsEngineEnum.ShoneJs],
        _ => [JsEngineEnum.ClearScriptV8, JsEngineEnum.ShoneJs, JsEngineEnum.Jaunt]
    };

    private static async Task<SiteMetrics> RunSiteAsync(Site site, JsEngineEnum engine, Options options)
    {
        var stopwatch = Stopwatch.StartNew();
        var errors = new List<HtmlScriptError>();
        var consoleMessages = new ConcurrentQueue<string>();
        double? domContentLoadedMs = null;
        using var context = new PumpContext();
        var completion = new TaskCompletionSource<SiteMetrics>(TaskCreationOptions.RunContinuationsAsynchronously);

        context.Post(async _ =>
        {
            UIRoot? root = null;
            HtmlBrowser? browser = null;
            try
            {
                var frames = new MeasurementFrames();
                root = frames.CreateRoot(ViewportWidth, ViewportHeight);

                browser = new HtmlBrowser(new HtmlBrowserOptions
                {
                    ScriptMode = HtmlBrowserScriptMode.TrustedInProcess,
                    AllowTrustedCrossOriginRequests = true,
                    RequestTimeout = options.Timeout,
                    ScheduleFrame = frames.Schedule,
                    FrameClock = frames.Now,
                    MaximumResponseBytes = options.MaximumResponseBytes,
                    MaximumPageImagePixels = options.MaximumPageImagePixels,
                    MaximumPageResources = options.MaximumPageResources,
                    MaximumPageResourceBytes = options.MaximumPageResourceBytes,
                    ScriptOptions = new HtmlPageOptions
                    {
                        ScriptEngine = engine,
                        MaximumTimers = options.MaximumTimers,
                        ScriptTimeout = options.ScriptTimeout,
                        PageScriptTimeout = options.PageScriptTimeout,
                        MaximumExecutionSteps = options.MaximumExecutionSteps,
                        MaximumLoopIterations = options.MaximumLoopIterations,
                        OnDomContentLoaded = () =>
                        {
                            domContentLoadedMs = stopwatch.Elapsed.TotalMilliseconds;
                            if (site.Key == "hainan-tax" && browser?.Page is { } diagnosticPage)
                            {
                                var host = typeof(HtmlPage).GetField("_scripts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(diagnosticPage);
                                var diagnostic = diagnosticPage.Document.CreateElement("script");
                                host?.GetType().GetMethod("RunInlineScript", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                                    ?.Invoke(host, [diagnostic, "const setup=()=>{const e=document.querySelector('[data-v-560f18fa]'),v=e&&e.__vue__;if(!v)return false;const V=v.$options._base;V.config.errorHandler=(err,vm,info)=>document.body.setAttribute('data-vue-error',String(err)+' | '+info+' | vm='+String(vm&&vm.$options&&vm.$options.name)+' tag='+String(vm&&vm.$el&&vm.$el.tagName)+' outer='+String(vm&&vm.$el&&vm.$el.outerHTML)+' | '+String(err.stack));V.config.warnHandler=(msg,vm,trace)=>document.body.setAttribute('data-vue-warn',String(msg)+' | '+trace);document.body.setAttribute('data-vue-hook','ok');return true};if(!setup()){const h=setInterval(()=>{if(setup())clearInterval(h)},25);setTimeout(()=>clearInterval(h),5000)}", 998, false]);
                            }
                        },
                        OnOwnerTaskCompleted = frames.RecordTask,
                        OnConsoleOutput = (level, message) => consoleMessages.Enqueue($"{level}: {message}"),
                        OnScriptError = error => { lock (errors) errors.Add(error); }
                    },
                    GetLayoutMetrics = static () => new HtmlLayoutMetrics(ViewportWidth, ViewportHeight)
                }, context);

                var view = new HtmlBrowserView(browser)
                {
                    UseLayoutSurface = true,
                    EnableSameOriginFrames = true
                };
                root.Mount(view);

                stopwatch.Restart();
                await browser.NavigateAsync(site.Url);
                var navigationMs = stopwatch.Elapsed.TotalMilliseconds;

                await frames.SettleAsync(root, view, options.SettleMilliseconds);
                if (site.Key == "hainan-tax" && browser.Page is { } diagnosticPage)
                {
                    var host = typeof(HtmlPage).GetField("_scripts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(diagnosticPage);
                    var diagnostic = diagnosticPage.Document.CreateElement("script");
                    host?.GetType().GetMethod("RunInlineScript", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                        ?.Invoke(host, [diagnostic, "const root=document.querySelector('[data-v-560f18fa]');const vm=root?.__vue__;try{const pv=vm?.$children?.[0]?.$children?.[0];const vn=pv?._render();document.body.setAttribute('data-render-probe',String(vn?.tag||vn?.text||'null'))}catch(e){document.body.setAttribute('data-render-probe-error',String(e))}const chain=[];let cur=vm;for(let i=0;i<5&&cur;i++){chain.push({n:cur.$options?.name||null,el:cur.$el?.outerHTML?.slice(0,80),count:cur.$children?.length});cur=cur.$children?.[0]}try{const Vue=vm?.$options?._base;if(Vue)Vue.config.errorHandler=(e,v,info)=>document.body.setAttribute('data-vue-error',String(e)+' | '+info);vm?.$forceUpdate();vm?.$children?.[0]?.$forceUpdate();vm?.$children?.[0]?.$children?.[0]?.$forceUpdate()}catch(e){document.body.setAttribute('data-debug-error',String(e))}document.body.setAttribute('data-debug', JSON.stringify({chunk:typeof window.webpackJsonp_txdemo,isArray:Array.isArray(window.webpackJsonp_txdemo),push:typeof window.webpackJsonp_txdemo?.push,pushIsNative:window.webpackJsonp_txdemo?.push===Array.prototype.push,ownPush:Object.hasOwn(window.webpackJsonp_txdemo,'push'),chunkLength:window.webpackJsonp_txdemo?.length,config:!!window.STATIC_ENV_CONFIG,root:!!root,vue:typeof root?.__vue__,route:root?.__vue__?.$route?.fullPath,children:root?.__vue__?.$children?.length,childName:root?.__vue__?.$children?.[0]?.$options?.name,childChildren:root?.__vue__?.$children?.[0]?.$children?.length,grandName:root?.__vue__?.$children?.[0]?.$children?.[0]?.$options?.name,grandHtml:root?.__vue__?.$children?.[0]?.$children?.[0]?.$el?.outerHTML,matched:root?.__vue__?.$router?.history?.current?.matched?.length,componentType:typeof root?.__vue__?.$router?.history?.current?.matched?.[0]?.components?.default,componentKeys:Object.keys(root?.__vue__?.$router?.history?.current?.matched?.[0]?.components?.default||{}),resolved:!!root?.__vue__?.$router?.history?.current?.matched?.[0]?.components?.default?.resolved,chain,html:root?.innerHTML,scripts:Array.from(document.scripts).map(s=>s.src)}));", 999, false]);
                    Console.WriteLine("Hainan script diagnostics: " + diagnosticPage.Document.Body?.GetAttribute("data-debug") + " | Render=" + diagnosticPage.Document.Body?.GetAttribute("data-render-probe") + " | RenderError=" + diagnosticPage.Document.Body?.GetAttribute("data-render-probe-error") + " | VueError=" + diagnosticPage.Document.Body?.GetAttribute("data-vue-error") + " | DebugError=" + diagnosticPage.Document.Body?.GetAttribute("data-debug-error"));
                }

                if (site.Key == "hainan-tax") Console.WriteLine("Hainan console: " + string.Join(" || ", consoleMessages));
                if (Environment.GetEnvironmentVariable("SC_DEBUG_CONSOLE") == "1")
                    foreach (var line in consoleMessages.Take(40)) Console.WriteLine("CONSOLE " + site.Key + ": " + line);
                if (Environment.GetEnvironmentVariable("SC_DIAG_JS") is { Length: > 0 } diagSource && browser.Page is { } diagPage)
                {
                    var diagHost = typeof(HtmlPage).GetField("_scripts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(diagPage);
                    var diagElement = diagPage.Document.CreateElement("script");
                    var diagMethod = diagHost?.GetType().GetMethod("RunInlineScript", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    try { diagMethod?.Invoke(diagHost, [diagElement, diagSource, 997, false]); }
                    catch (Exception diagError) { Console.WriteLine("SC_DIAG_ERR=" + diagError); }
                    Console.WriteLine("SC_DIAG=" + diagPage.Document.Body?.GetAttribute("data-diag") + " host=" + diagHost?.GetType().Name + " method=" + diagMethod?.Name);
                    if (Environment.GetEnvironmentVariable("SC_DUMP_HTML") is { Length: > 0 } dumpPath)
                        File.WriteAllText(Path.Combine(dumpPath, $"jaunt-{site.Key}.html"), diagPage.Document.DocumentElement?.OuterHtml ?? "");
                }
                HtmlScriptError[] snapshot;
                lock (errors) snapshot = [.. errors];
                var metrics = Measure(site, engine, browser, view, snapshot, stopwatch);
                if (browser.Page is not null) frames.Record(view, metrics);
                metrics.DomContentLoadedMs = domContentLoadedMs;
                metrics.NavigationMs = navigationMs;
                completion.TrySetResult(metrics);
            }
            catch (Exception error)
            {
                completion.TrySetResult(Failure(site, engine, error, stopwatch));
            }
            finally
            {
                try { root?.Unmount(); } catch { /* best effort */ }
                try { browser?.Dispose(); } catch { /* best effort */ }
            }
        }, null);

        try
        {
            return await completion.Task.WaitAsync(options.MeasurementTimeout);
        }
        catch (TimeoutException)
        {
            return new SiteMetrics
            {
                Key = site.Key, Name = site.Name, Category = site.Category, Url = site.Url, Engine = engine.ToString(),
                Verdict = "TIMEOUT", Status = "navigation timed out",
                ElapsedMs = stopwatch.Elapsed.TotalMilliseconds
            };
        }
    }

    private static async Task<SiteMetrics> RunIsolatedWithBudgetRetryAsync(Site site, JsEngineEnum engine, Options options)
    {
        var first = await RunIsolatedAsync(site, engine, options);
        first.BudgetAttempts = 1;
        if (!options.RetryOnBudget || engine == JsEngineEnum.ClearScriptV8 || first.HttpStatus >= 400 || first.Verdict == "RESTRICTED" ||
            first.ScriptBudgetExceeded == 0 && first.ResourceBudgetFailures == 0) return first;

        var escalated = options.WithEscalatedBudgets(
            scripts: first.ScriptBudgetExceeded > 0, resources: first.ResourceBudgetFailures > 0);
        if (escalated.Budgets == options.Budgets) return first;
        var retry = await RunIsolatedAsync(site, engine, escalated);
        retry.InitialBudgets = options.Budgets;
        retry.Budgets ??= escalated.Budgets;
        retry.InitialTextChars = first.TextChars;
        retry.InitialLayoutItems = first.LayoutItems;
        retry.InitialVerdict = first.Verdict;
        if (RetryLostPage(first, retry))
        {
            first.RetryBudgets = escalated.Budgets;
            first.BudgetAttempts = 2;
            first.InitialScriptBudgetExceeded = first.ScriptBudgetExceeded;
            first.InitialResourceBudgetFailures = first.ResourceBudgetFailures;
            first.BudgetEscalated = true;
            first.RetryStatus = $"{retry.Verdict}: {retry.Status} (items={retry.LayoutItems}, text={retry.TextChars})";
            return first;
        }
        retry.BudgetAttempts = 2;
        retry.InitialScriptBudgetExceeded = first.ScriptBudgetExceeded;
        retry.InitialResourceBudgetFailures = first.ResourceBudgetFailures;
        retry.BudgetEscalated = true;
        return retry;
    }

    private static bool RetryLostPage(SiteMetrics first, SiteMetrics retry) =>
        retry.Verdict is "TIMEOUT" or "HANG" or "CRASH" or "FAIL" ||
        first.LayoutItems > 0 && (retry.HttpStatus >= 400 || retry.LayoutItems == 0 ||
            retry.Verdict == "RESTRICTED" && first.Verdict != "RESTRICTED");

    // Runs one site+engine in a child process so a runaway page script can be killed
    // instead of blocking (or starving the CPU of) every later measurement.
    private static async Task<SiteMetrics> RunIsolatedAsync(Site site, JsEngineEnum engine, Options options)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot resolve the host executable.");
        var resultFile = Path.Combine(Path.GetTempPath(), $"sitecompare-{site.Key}-{engine}-{Guid.NewGuid():N}.json");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.CurrentDirectory
        };
        // A framework-dependent DLL can be launched through dotnet instead of its
        // apphost; the child still needs this assembly before the mode arguments.
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var argument in new[]
                 {
                     "once", "--site", site.Key, "--engine", EngineSwitch(engine),
                     "--timeout-seconds", ((int)options.Timeout.TotalSeconds).ToString(CultureInfo.InvariantCulture),
                     "--settle-ms", options.SettleMilliseconds.ToString(CultureInfo.InvariantCulture),
                     "--script-timeout-seconds", ((int)options.ScriptTimeout.TotalSeconds).ToString(CultureInfo.InvariantCulture),
                     "--page-script-timeout-seconds", ((int)options.PageScriptTimeout.TotalSeconds).ToString(CultureInfo.InvariantCulture),
                     "--max-execution-steps", options.MaximumExecutionSteps.ToString(CultureInfo.InvariantCulture),
                     "--max-loop-iterations", options.MaximumLoopIterations.ToString(CultureInfo.InvariantCulture),
                     "--max-timers", options.MaximumTimers.ToString(CultureInfo.InvariantCulture),
                     "--max-page-image-pixels", options.MaximumPageImagePixels.ToString(CultureInfo.InvariantCulture),
                     "--max-response-bytes", options.MaximumResponseBytes.ToString(CultureInfo.InvariantCulture),
                     "--max-page-resources", options.MaximumPageResources.ToString(CultureInfo.InvariantCulture),
                     "--max-page-resource-bytes", options.MaximumPageResourceBytes.ToString(CultureInfo.InvariantCulture),
                     "--out", resultFile
                 })
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start the child process.");
        _ = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        var watchdog = options.MeasurementTimeout + TimeSpan.FromSeconds(10);
        using var budget = new CancellationTokenSource(watchdog);
        try { await process.WaitForExitAsync(budget.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
            try { File.Delete(resultFile); } catch { /* best effort */ }
            return new SiteMetrics
            {
                Key = site.Key, Name = site.Name, Category = site.Category, Url = site.Url, Engine = engine.ToString(),
                Verdict = "HANG", Status = "page script never yielded; child process killed",
                ElapsedMs = watchdog.TotalMilliseconds
            };
        }
        try
        {
            if (File.Exists(resultFile))
            {
                var rows = JsonSerializer.Deserialize(File.ReadAllText(resultFile), JsonContext.Default.ListSiteMetrics);
                if (rows is { Count: > 0 }) return rows[0];
            }
        }
        catch { /* fall through to a status row */ }
        finally { try { File.Delete(resultFile); } catch { /* best effort */ } }
        return new SiteMetrics
        {
            Key = site.Key, Name = site.Name, Category = site.Category, Url = site.Url, Engine = engine.ToString(),
            Verdict = "CRASH", Status = $"child exited with code {process.ExitCode}: {Truncate(OneLine(await stderr), 400)}",
            ElapsedMs = 0
        };
    }

    private static SiteMetrics Measure(Site site, JsEngineEnum engine, HtmlBrowser browser, HtmlBrowserView view,
        HtmlScriptError[] errors, Stopwatch stopwatch)
    {
        var page = browser.Page;
        var metrics = new SiteMetrics
        {
            Key = site.Key,
            Name = site.Name,
            Category = site.Category,
            Url = site.Url,
            Engine = engine.ToString(),
            Status = browser.Status ?? "",
            FinalAddress = browser.Address?.AbsoluteUri,
            ElapsedMs = stopwatch.Elapsed.TotalMilliseconds,
            ScriptErrors = errors.Length,
            SiteScriptErrors = errors.Count(error => error.Kind == HtmlScriptErrorKind.SiteScriptSelfInsertion),
            ScriptBudgetExceeded = errors.Count(error => error.IsBudgetExceeded),
            ScriptNonBudgetErrors = errors.Count(error => !error.IsBudgetExceeded),
            ScriptErrorSamples = errors.OrderByDescending(error => error.IsBudgetExceeded).Take(24).Select(error =>
                (error.Kind == HtmlScriptErrorKind.SiteScriptSelfInsertion ? "[site: self-insertion] " : "") +
                $"{error.Source}: {error.Exception.GetType().Name}: {OneLine(error.Exception.Message)}").ToArray(),
            ScriptErrorLocations = errors.Where(error => error.ScriptStack is not null || error.PostMessageReceiverCategory is not null)
                .Take(12).Select(error => new ScriptErrorLocation(Truncate(error.Source, 120), Truncate(ErrorSignature(error), 180),
                    error.ScriptStack, error.PostMessageReceiverCategory)).ToArray(),
            ScriptErrorDistinct = errors.Select(ErrorSignature).Distinct(StringComparer.Ordinal).Count(),
            ScriptErrorGroups = errors
                .GroupBy(error => Truncate(ErrorSignature(error), 180), StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal),
            ScriptErrorSources = errors
                .GroupBy(error => Truncate(error.Source, 120), StringComparer.Ordinal)
                .OrderByDescending(group => group.Count())
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal)
        };
        if (page is null)
        {
            metrics.Verdict = "NOPAGE";
            return metrics;
        }

        metrics.Title = page.Title;
        metrics.ChallengeMarkup = page.Document.QuerySelector(
            "#captcha, #challenge-form, #cf-challenge-running, iframe[src*='captcha'], form[action*='challenge']") is not null;
        metrics.HttpStatus = page.DocumentResponseStatus is { } status ? (int)status : ParseHttpStatus(browser.Status);
        metrics.DomNodes = page.Document.All.Length;
        metrics.TopTags = page.Document.All
            .GroupBy(element => element.LocalName, StringComparer.Ordinal)
            .OrderByDescending(group => group.Count())
            .Take(12)
            .Select(group => $"{group.Key}:{group.Count()}")
            .ToArray();
        metrics.Letters = page.Document.DocumentElement?.TextContent.Count(char.IsLetterOrDigit) ?? 0;

        metrics.ScriptCount = page.Document.QuerySelectorAll("script").Length;
        metrics.StyleElementCount = page.Document.QuerySelectorAll("style").Length;
        var sheets = page.GetStylesheets();
        metrics.StyleSheets = sheets.Count;
        metrics.ExternalSheetLoaded = sheets.Count(sheet => !sheet.IsInline && sheet.CssText.Length > 0);
        metrics.ExternalSheetFailed = sheets.Count(sheet => !sheet.IsInline && sheet.CssText.Length == 0);
        metrics.CssChars = sheets.Sum(sheet => sheet.CssText.Length);
        metrics.CssRuleApprox = sheets.Sum(sheet => sheet.CssText.Count(character => character == '{'));
        metrics.CssMediaApprox = sheets.Sum(sheet => CountToken(sheet.CssText, "@media"));
        metrics.CssUrlApprox = sheets.Sum(sheet => CountToken(sheet.CssText, "url("));

        var layout = view.LayoutSurface?.LastLayout;
        if (layout is not null)
        {
            metrics.Layout = true;
            metrics.LayoutWidth = Math.Round(layout.Width, 1);
            metrics.LayoutHeight = Math.Round(layout.Height, 1);
            metrics.LayoutItems = layout.Items.Count;
            metrics.TextItems = layout.Items.Count(item => item.Text is { Length: > 0 });
            metrics.TextChars = layout.Items.Sum(item => item.Text?.Length ?? 0);
            metrics.BackgroundItems = layout.Items.Count(item => item.Background is { A: > 0 });
            metrics.BorderItems = layout.Items.Count(item => item.BorderWidth > 0);
            metrics.RadiusItems = layout.Items.Count(item => item.BorderRadius > 0);
            metrics.FixedItems = layout.Items.Count(item => item.Fixed);
            metrics.ScrollRegions = layout.ScrollRegions.Count;
            metrics.ImageItems = layout.Items.Count(item => item.Element.LocalName == "img" && item.ImageBounds is not null);
            metrics.ControlItems = layout.Items.Count(item => item.ControlBounds is not null);
            metrics.SvgInlineRects = layout.Items.Count(IsInlineSvgBox);
        }

        // Pending requests can include detached new Image() objects. Keep this
        // page-wide signal separate from the denominator of actual DOM images.
        metrics.ImgPending = page.PendingImageRequests;
        // Only <img> is counted here. Inline vectors never enter the image decoder.
        foreach (var image in page.Document.QuerySelectorAll("img"))
        {
            metrics.ImgCount++;
            var decoded = page.HasDecodedImage(image);
            if (decoded) metrics.ImgDecoded++;
            var src = (image.GetAttribute("src") ?? "").AsSpan().Trim();
            if (src.IsEmpty) metrics.ImgMissingSource++;
            if (page.IsImageDeferred(image))
            {
                metrics.ImgDeferred++;
                if (layout is not null && page.GetBoundingClientRect(image) is { Width: > 0, Height: > 0 } box)
                    metrics.FirstDeferredImageBoxTop = Math.Min(metrics.FirstDeferredImageBoxTop ?? box.Top, box.Top);
            }
            var suffix = src.IndexOfAny('?', '#');
            if (!src.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase) &&
                !(suffix < 0 ? src : src[..suffix]).EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) continue;
            metrics.SvgImageCount++;
            if (decoded) metrics.SvgImageDecoded++;
        }
        var inline = page.Document.QuerySelectorAll("svg");
        metrics.SvgInline = inline.Length;
        metrics.SvgInlineWithGeometry = inline
            .Count(svg => svg.QuerySelectorAll("path,rect,circle,polygon,polyline,line,ellipse,text,use").Length > 0);
        metrics.SvgSmilElements = page.Document.All.Count(e => e.NamespaceUri == "http://www.w3.org/2000/svg" &&
            e.LocalName is "animate" or "animateTransform" or "animateMotion" or "set");

        var canvases = page.Document.QuerySelectorAll("canvas").ToArray();
        metrics.CanvasCount = canvases.Length;
        var remainingCanvasBytes = 16 * 1024 * 1024;
        foreach (var canvas in canvases.Take(16))
        {
            var snapshot = page.GetCanvasSnapshot(canvas, remainingCanvasBytes);
            if (snapshot is null) continue;
            remainingCanvasBytes -= snapshot.Rgba.Length;
            metrics.CanvasFinalPixelSnapshots++;
            var lit = 0;
            for (var index = 3; index < snapshot.Rgba.Length; index += 4)
                if (snapshot.Rgba[index] != 0) lit++;
            if (lit > 0)
            {
                metrics.CanvasPainted++;
                metrics.CanvasLitPixels += lit;
            }
        }

        metrics.IframeCount = page.Document.QuerySelectorAll("iframe").Length;

        var failures = page.ResourceFailures;
        metrics.ResourceFailures = failures.Count;
        metrics.ResourceBudgetFailures = failures.Count(failure => failure.Category == HtmlResourceFailureCategory.Budget);
        metrics.ImageBudgetFailures = failures.Count(failure => failure.Category == HtmlResourceFailureCategory.Budget &&
            failure.Kind.Equals("image", StringComparison.OrdinalIgnoreCase));
        metrics.FailureKinds = failures
            .GroupBy(failure => $"{failure.Kind}/{failure.Category}")
            .OrderByDescending(group => group.Count())
            .ToDictionary(group => group.Key, group => group.Count());
        metrics.FailureSamples = failures.Take(3)
            .Select(failure => $"{failure.Kind}:{failure.Category}:{OneLine(failure.Message)}").ToArray();

        metrics.Verdict = Verdict(metrics);
        return metrics;
    }

    private static bool IsInlineSvgBox(HtmlDrawItem item) => item.Element.LocalName == "svg" && item.ImageBounds is not null;

    private static string Verdict(SiteMetrics metrics)
    {
        if (metrics.HttpStatus is >= 400) return "HTTP" + metrics.HttpStatus;
        // Require independent evidence: a captcha widget in a normal login form isn't an interstitial.
        var title = metrics.Title.Trim();
        if (metrics.ChallengeMarkup && title is "安全验证" or "人机验证" or "访问验证" or "Just a moment..." or "Security Verification")
            return "RESTRICTED";
        if (Uri.TryCreate(metrics.FinalAddress, UriKind.Absolute, out var final) &&
            Uri.TryCreate(metrics.Url, UriKind.Absolute, out var requested) &&
            (final.Host != requested.Host || final.AbsolutePath != requested.AbsolutePath) &&
            (title == "安全限制" && final.AbsolutePath.EndsWith("/error", StringComparison.OrdinalIgnoreCase) ||
             title.EndsWith("验证", StringComparison.Ordinal) && final.Host.StartsWith("verify.", StringComparison.OrdinalIgnoreCase) ||
             title == "Sina Visitor System" && final.AbsolutePath.StartsWith("/visitor/", StringComparison.OrdinalIgnoreCase)))
            return "RESTRICTED";
        if (metrics.DomNodes < 20) return "EMPTY";
        if (metrics.ScriptErrors > metrics.SiteScriptErrors && metrics.LayoutItems == 0) return "BROKEN";
        if (metrics.LayoutItems == 0) return "NOLAYOUT";
        if (metrics.ResourceBudgetFailures > 0 || metrics.LayoutItems < 10) return "RESOURCE-LIMITED";
        if (metrics.ScriptErrors > metrics.SiteScriptErrors) return "PARTIAL";
        return "OK";
    }

    private static void VerifyImageSampling()
    {
        var options = new Options();
        var minimum = options.SettleMilliseconds;
        var deadline = minimum + SettleWindow.MaximumExtensionMs;
        var window = new SettleWindow(minimum);
        if (minimum != 3_000 || window.ShouldFinish(minimum - 1, true, 2, 0) || !window.ShouldFinish(minimum, true, 2, 0))
            throw new InvalidOperationException("Quiet pages should respect the default three-second minimum.");
        if (window.ShouldFinish(minimum + 250, true, 0, 0) || !window.ShouldFinish(minimum + 1_000, true, 0, 0))
            throw new InvalidOperationException("Persistent script work needs a bounded catch-up.");
        var images = new SettleWindow(minimum);
        if (images.ShouldFinish(minimum + 1_000, true, 0, 5) || images.ShouldFinish(deadline - 1, true, 0, 1) ||
            !images.ShouldFinish(deadline, true, 0, 1) || options.MeasurementTimeout <= options.Timeout + TimeSpan.FromMilliseconds(deadline))
            throw new InvalidOperationException("Image work must extend sampling within the outer timeout.");
        var drained = new SettleWindow(minimum);
        if (drained.ShouldFinish(minimum + 2_000, true, 0, 1) || drained.ShouldFinish(minimum + 2_016, true, 1, 0) ||
            !drained.ShouldFinish(minimum + 2_032, true, 2, 0))
            throw new InvalidOperationException("Stop after owner delivery and two quiet frames, not the full extension.");
        var sample = new SiteMetrics { ImgCount = 395, ImgDeferred = 227, ImgDecoded = 167, ImgPending = 1 };
        if (sample.ImgEffectiveCount != 168) throw new InvalidOperationException("Only deferred images leave the DOM denominator.");
    }

    private static void VerifyVerdict()
    {
        VerifyImageSampling();
        var aliCloudLikePage = new SiteMetrics
        {
            DomNodes = 100,
            LayoutItems = 1,
            ImgCount = 81,
            ResourceFailures = 81,
            ResourceBudgetFailures = 81,
            ImageBudgetFailures = 81
        };
        if (Verdict(aliCloudLikePage) != "RESOURCE-LIMITED")
            throw new InvalidOperationException("A one-item layout with 81 image budget failures must not be OK.");
        var healthyPage = new SiteMetrics { DomNodes = 100, LayoutItems = 20 };
        if (Verdict(healthyPage) != "OK")
            throw new InvalidOperationException("A healthy page with layout and no errors should remain OK.");
        var siteError = new SiteMetrics { DomNodes = 100, LayoutItems = 20, ScriptErrors = 1, SiteScriptErrors = 1 };
        if (Verdict(siteError) != "OK") throw new InvalidOperationException("A self-insertion should not downgrade the engine verdict.");
        siteError.ScriptErrors++;
        if (Verdict(siteError) != "PARTIAL") throw new InvalidOperationException("Other script errors must remain visible.");
        if (!RetryLostPage(healthyPage, new SiteMetrics { Verdict = "EMPTY" }) ||
            RetryLostPage(healthyPage, new SiteMetrics { Verdict = "PARTIAL", LayoutItems = 30 }))
            throw new InvalidOperationException("Budget retry must keep prior layout if the retry produces no page.");
        var restricted = new SiteMetrics { Url = "https://example.org/", FinalAddress = "https://example.org/login/error",
            Title = "安全限制", DomNodes = 49, LayoutItems = 18, TextChars = 28 };
        restricted.Verdict = Verdict(restricted);
        if (restricted.Verdict != "RESTRICTED" || !RetryLostPage(healthyPage, restricted))
            throw new InvalidOperationException("A redirected restriction page must not replace an existing page or count as OK.");
        restricted.FinalAddress = "https://example.org/home";
        if (Verdict(restricted) != "OK") throw new InvalidOperationException("Ordinary redirects should retain the layout verdict.");
        restricted.FinalAddress = "https://verify.example.org/check";
        restricted.Title = " 旅行验证 ";
        if (Verdict(restricted) != "RESTRICTED") throw new InvalidOperationException("Verification redirects require review.");
        restricted.Title = "普通文章";
        if (Verdict(restricted) != "OK") throw new InvalidOperationException("A host name alone is not a challenge.");
        restricted.FinalAddress = "https://passport.example.org/visitor/visitor";
        restricted.Title = "Sina Visitor System";
        restricted.DomNodes = 7;
        if (Verdict(restricted) != "RESTRICTED") throw new InvalidOperationException("Visitor interstitials are not empty pages.");
        restricted.FinalAddress = restricted.Url;
        restricted.Title = "安全验证";
        restricted.ChallengeMarkup = true;
        if (Verdict(restricted) != "RESTRICTED") throw new InvalidOperationException("In-place challenges need not redirect.");
        restricted.HttpStatus = 403;
        if (Verdict(restricted) != "HTTP403") throw new InvalidOperationException("HTTP failures take precedence over challenge heuristics.");
        restricted.HttpStatus = 200;
        restricted.DomNodes = 500;
        restricted.Title = "验证码教程";
        if (Verdict(restricted) != "OK") throw new InvalidOperationException("An embedded widget is not a challenge page.");
        var limits = Options.Parse(["--max-page-resources", HtmlBrowser.HardPageResources.ToString(),
            "--max-page-image-pixels", HtmlBrowser.HardPageImagePixels.ToString()]);
        var capped = limits.WithEscalatedBudgets(false, true);
        if (capped.MaximumPageImagePixels != HtmlBrowser.HardPageImagePixels || capped.MaximumPageResources != HtmlBrowser.HardPageResources)
            throw new InvalidOperationException("Retries must not exceed transport caps.");
        var original = new Options();
        if (original.MaximumPageResources != new HtmlBrowserOptions().MaximumPageResources || original.MaximumPageResources < 1024 ||
            original.MaximumPageResourceBytes != new HtmlBrowserOptions().MaximumPageResourceBytes || original.MaximumPageResourceBytes < 64 * 1024 * 1024)
            throw new InvalidOperationException("SiteCompare must use browser resource defaults.");
        var script = original.WithEscalatedBudgets(scripts: true, resources: false);
        var resources = original.WithEscalatedBudgets(scripts: false, resources: true);
        if (script.ScriptTimeout <= original.ScriptTimeout || script.MaximumPageResources != original.MaximumPageResources ||
            resources.ScriptTimeout != original.ScriptTimeout || resources.MaximumPageResources <= original.MaximumPageResources)
            throw new InvalidOperationException("A retry must only raise the exhausted type of budget.");
    }

    private static SiteMetrics Failure(Site site, JsEngineEnum engine, Exception error, Stopwatch stopwatch) => new()
    {
        Key = site.Key,
        Name = site.Name,
        Category = site.Category,
        Url = site.Url,
        Engine = engine.ToString(),
        Verdict = "FAIL",
        Status = OneLine(error.Message),
        ElapsedMs = stopwatch.Elapsed.TotalMilliseconds
    };

    private static int ParseHttpStatus(string? status)
    {
        if (status is null) return 0;
        var parts = status.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && parts[0].Equals("HTTP", StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var code) ? code : 0;
    }

    private static int CountToken(string text, string token)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(token, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += token.Length;
        }
        return count;
    }

    internal static string OneLine(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string ErrorSignature(HtmlScriptError error) =>
        $"{error.Exception.GetType().Name}: {OneLine(error.Exception.Message)}";

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length] + "…";

    // ---- feature probe -------------------------------------------------------------------

    private static async Task RunProbeAsync(Options options)
    {
        var expected = ProbePage.Tests.Select(test => test.Name).ToArray();
        foreach (var engine in EnginesFor(options.Engine))
        {
            var errors = new List<HtmlScriptError>();
            using var context = new PumpContext();
            var completion = new TaskCompletionSource<(string[] Values, string Layout)>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Post(async _ =>
            {
                UIRoot? root = null;
                try
                {
                    var frames = new MeasurementFrames();
                    root = frames.CreateRoot(ViewportWidth, ViewportHeight);
                    using var page = HtmlPage.Parse(ProbePage.Build(), new HtmlPageOptions
                    {
                        ScriptEngine = engine,
                        FrameClock = frames.Now,
                        ScheduleFrame = frames.Schedule,
                        OnScriptError = error => { lock (errors) errors.Add(error); }
                    });
                    var view = new HtmlBrowserView(page) { UseLayoutSurface = true };
                    root.Mount(view);
                    await frames.SettleAsync(root, view, options.SettleMilliseconds);
                    var metrics = new SiteMetrics();
                    frames.Record(view, metrics);

                    var report = view.Page.Document.GetElementById("report");
                    var values = new string[expected.Length];
                    for (var index = 0; index < expected.Length; index++)
                        values[index] = report?.GetAttribute($"data-p{index}") ?? "PARSE-ERROR";

                    var layout = view.LayoutSurface?.LastLayout;
                    var svgRects = layout?.Items.Count(IsInlineSvgBox) ?? 0;
                    var summary = $"layoutItems={layout?.Items.Count ?? 0} textChars={layout?.Items.Sum(item => item.Text?.Length ?? 0) ?? 0} " +
                                  $"boxItems={layout?.Items.Count(item => item.Text is not { Length: > 0 }) ?? 0} inlineSvgBoxes={svgRects} " +
                                  $"inlineSvgPainted={metrics.SvgInlinePainted} height={layout?.Height ?? 0:F0} scriptErrors={errors.Count} " +
                                  $"frames={metrics.FramesAdvanced} virtualMs={metrics.FrameTimeMs:F0} wallSettleMs={metrics.SettleMs.GetValueOrDefault():F0} " +
                                  $"raf={metrics.RafCallbacks}/{metrics.PendingRaf} canvasCandidates/samples/changedPixels={metrics.CanvasCandidates}/{metrics.CanvasComparableSamples}/{metrics.CanvasChangedPixels} " +
                                  $"css={metrics.CssAnimations} waapi={metrics.WaapiAnimations} svgVisible={metrics.SvgInlineVisible} " +
                                  $"svgAnimated={metrics.SvgInlineAnimated} unresolvedUses={metrics.SvgUnresolvedUses} videoDom={metrics.VideoCount} " +
                                  $"posterAttr/requestAttempts/decoded/painted={metrics.PostersWithAttribute}/{metrics.PosterRequestAttempts}/{metrics.PostersDecoded}/{metrics.PostersPainted} " +
                                  $"videoFramePainted/ready={metrics.VideoFramesPainted}/{metrics.VideoFramesReady} ({metrics.VideoPlaybackMeasurement})";
                    completion.TrySetResult((values, summary));
                }
                catch (Exception error)
                {
                    completion.TrySetResult(([], "__fatal=" + OneLine(error.Message)));
                }
                finally
                {
                    try { root?.Unmount(); } catch { /* best effort */ }
                }
            }, null);

            var (results, layoutSummary) = await completion.Task.WaitAsync(TimeSpan.FromSeconds(60));
            Console.WriteLine($"===== {engine} =====");
            var passed = 0;
            for (var index = 0; index < expected.Length; index++)
            {
                var value = index < results.Length ? results[index] : "PARSE-ERROR";
                if (value == "PASS") passed++;
                Console.WriteLine($"{expected[index],-28} {value}");
            }
            Console.WriteLine($"__summary pass={passed}/{expected.Length} {layoutSummary}");
        }
    }
}

internal sealed class Options
{
    public const string Usage =
        "Usage: ShoneHtml.SiteCompare [sites|probe|verify-verdict|once] [--engine v8|shone|jaunt|both|all] [--isolate] [--site key]... [--timeout-seconds N] [--settle-ms N] [--script-timeout-seconds N] [--page-script-timeout-seconds N] [--max-execution-steps N] [--max-loop-iterations N] [--max-timers N] [--max-page-image-pixels N] [--max-response-bytes N] [--max-page-resources N] [--max-page-resource-bytes N] [--retry-on-budget] [--profile file.json] [--out file.json]";

    public string Mode { get; private set; } = "sites";
    public string Engine { get; private set; } = "all";
    public bool Isolate { get; private set; }
    public List<string>? Sites { get; private set; }
    public TimeSpan Timeout { get; private set; } = TimeSpan.FromSeconds(12);
    public int SettleMilliseconds { get; private set; } = 3000;
    public TimeSpan MeasurementTimeout => Timeout + TimeSpan.FromMilliseconds(SettleMilliseconds + SettleWindow.MaximumExtensionMs)
        + TimeSpan.FromSeconds(5);
    public TimeSpan ScriptTimeout { get; private set; } = TimeSpan.FromSeconds(3);
    public TimeSpan PageScriptTimeout { get; private set; } = TimeSpan.FromSeconds(60);
    public int MaximumExecutionSteps { get; private set; } = 30_000_000;
    public int MaximumLoopIterations { get; private set; } = 5_000_000;
    private static readonly HtmlBrowserOptions Defaults = new();
    public int MaximumTimers { get; private set; } = Defaults.ScriptOptions.MaximumTimers;
    public int MaximumPageImagePixels { get; private set; } = Defaults.MaximumPageImagePixels;
    public int MaximumResponseBytes { get; private set; } = Defaults.MaximumResponseBytes;
    public int MaximumPageResources { get; private set; } = Defaults.MaximumPageResources;
    public int MaximumPageResourceBytes { get; private set; } = Defaults.MaximumPageResourceBytes;
    public RunBudgets Budgets => new(MaximumPageResources, MaximumPageResourceBytes, MaximumResponseBytes, MaximumPageImagePixels, MaximumTimers,
        MaximumExecutionSteps, MaximumLoopIterations, (int)ScriptTimeout.TotalSeconds, (int)PageScriptTimeout.TotalSeconds);
    public bool RetryOnBudget { get; private set; }
    public string? ProfilePath { get; private set; }
    public string? Output { get; private set; }
    private JsonElement? _siteProfiles;

    public Options ForSite(string key)
    {
        var site = Copy();
        if (_siteProfiles is { ValueKind: JsonValueKind.Object } profiles)
        {
            var profile = profiles.EnumerateObject().FirstOrDefault(property => property.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (profile.Value.ValueKind == JsonValueKind.Object) site.ApplyBudgetProfile(profile.Value);
        }
        return site;
    }

    public Options WithEscalatedBudgets(bool scripts, bool resources) => new()
    {
        Mode = Mode, Engine = Engine, Isolate = Isolate, Sites = Sites,
        Timeout = Timeout, SettleMilliseconds = SettleMilliseconds, Output = Output,
        ScriptTimeout = scripts ? TimeSpan.FromSeconds(Math.Min(120, ScriptTimeout.TotalSeconds * 2)) : ScriptTimeout,
        PageScriptTimeout = scripts ? TimeSpan.FromSeconds(Math.Min(300, PageScriptTimeout.TotalSeconds * 2)) : PageScriptTimeout,
        MaximumExecutionSteps = scripts ? (int)Math.Min(100_000_000L, (long)MaximumExecutionSteps * 2) : MaximumExecutionSteps,
        MaximumLoopIterations = scripts ? (int)Math.Min(50_000_000L, (long)MaximumLoopIterations * 2) : MaximumLoopIterations,
        MaximumTimers = scripts ? Math.Min(65_536, MaximumTimers * 2) : MaximumTimers,
        MaximumPageImagePixels = resources ? Math.Min(HtmlBrowser.HardPageImagePixels, MaximumPageImagePixels * 2) : MaximumPageImagePixels,
        MaximumResponseBytes = resources ? Math.Min(HtmlBrowser.HardResponseBytes, MaximumResponseBytes * 2) : MaximumResponseBytes,
        MaximumPageResources = resources ? Math.Min(HtmlBrowser.HardPageResources, MaximumPageResources * 2) : MaximumPageResources,
        MaximumPageResourceBytes = resources ? Math.Min(HtmlBrowser.HardPageResourceBytes, MaximumPageResourceBytes * 2) : MaximumPageResourceBytes,
        RetryOnBudget = false
    };

    private Options Copy() => new()
    {
        Mode = Mode, Engine = Engine, Isolate = Isolate, Sites = Sites,
        Timeout = Timeout, SettleMilliseconds = SettleMilliseconds,
        ScriptTimeout = ScriptTimeout, PageScriptTimeout = PageScriptTimeout,
        MaximumExecutionSteps = MaximumExecutionSteps, MaximumLoopIterations = MaximumLoopIterations,
        MaximumTimers = MaximumTimers, MaximumPageImagePixels = MaximumPageImagePixels,
        MaximumResponseBytes = MaximumResponseBytes, MaximumPageResources = MaximumPageResources, MaximumPageResourceBytes = MaximumPageResourceBytes,
        RetryOnBudget = RetryOnBudget, ProfilePath = ProfilePath, Output = Output, _siteProfiles = _siteProfiles
    };

    private void ApplyBudgetProfile(JsonElement profile)
    {
        foreach (var property in profile.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Number)
                throw new ArgumentException($"{property.Name} must be an integer.");
            ApplyBudget(property.Name, property.Value.GetRawText());
        }
    }

    private void ApplyBudget(string option, string value)
    {
        var name = option.Replace("-", "").Replace("_", "").ToLowerInvariant().Replace("maximum", "max");
        int Read(int maximum) => ParseBounded(value, 1, maximum, option);
        switch (name)
        {
            case "scripttimeoutseconds": ScriptTimeout = TimeSpan.FromSeconds(Read(120)); break;
            case "pagescripttimeoutseconds": PageScriptTimeout = TimeSpan.FromSeconds(Read(300)); break;
            case "maxexecutionsteps": MaximumExecutionSteps = Read(100_000_000); break;
            case "maxloopiterations": MaximumLoopIterations = Read(50_000_000); break;
            case "maxtimers": MaximumTimers = Read(65_536); break;
            case "maxpageimagepixels": MaximumPageImagePixels = Read(HtmlBrowser.HardPageImagePixels); break;
            case "maxresponsebytes": MaximumResponseBytes = Read(HtmlBrowser.HardResponseBytes); break;
            case "maxpageresources": MaximumPageResources = Read(HtmlBrowser.HardPageResources); break;
            case "maxpageresourcebytes": MaximumPageResourceBytes = Read(HtmlBrowser.HardPageResourceBytes); break;
            default: throw new ArgumentException($"Unknown budget option: {option}");
        }
    }

    private static int ParseBounded(string value, int minimum, int maximum, string option)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < minimum || parsed > maximum)
            throw new ArgumentException($"{option} must be {minimum}..{maximum}.");
        return parsed;
    }

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] != "--profile") continue;
            if (index + 1 >= args.Length) throw new ArgumentException("--profile requires a JSON file.");
            options.ProfilePath = args[index + 1];
            using var profileDocument = JsonDocument.Parse(File.ReadAllText(options.ProfilePath));
            var profileRoot = profileDocument.RootElement;
            if (profileRoot.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("--profile JSON must be an object.");
            if (profileRoot.TryGetProperty("defaults", out var profileDefaults) && profileDefaults.ValueKind == JsonValueKind.Object)
                options.ApplyBudgetProfile(profileDefaults);
            if (profileRoot.TryGetProperty("sites", out var profileSites) && profileSites.ValueKind == JsonValueKind.Object)
                options._siteProfiles = profileSites.Clone();
            else
                options._siteProfiles = profileRoot.Clone();
            foreach (var site in options._siteProfiles.Value.EnumerateObject())
            {
                if (site.Value.ValueKind != JsonValueKind.Object)
                    throw new ArgumentException($"Profile '{site.Name}' must be an object.");
                options.Copy().ApplyBudgetProfile(site.Value);
            }
            break;
        }
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "sites":
                    options.Mode = "sites";
                    break;
                case "once":
                    options.Mode = "once";
                    break;
                case "--isolate":
                    options.Isolate = true;
                    break;
                case "probe":
                    options.Mode = "probe";
                    break;
                case "verify-verdict":
                    options.Mode = "verify-verdict";
                    break;
                case "--engine" when index + 1 < args.Length:
                    options.Engine = args[++index].ToLowerInvariant();
                    if (options.Engine is not ("v8" or "shone" or "jaunt" or "both" or "all"))
                        throw new ArgumentException($"--engine must be v8|shone|jaunt|both|all, got '{options.Engine}'.");
                    break;
                case "--site" when index + 1 < args.Length:
                    (options.Sites ??= []).Add(args[++index]);
                    break;
                case "--timeout-seconds" when index + 1 < args.Length:
                    if (!int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 120)
                        throw new ArgumentException("--timeout-seconds must be 1..120.");
                    options.Timeout = TimeSpan.FromSeconds(seconds);
                    break;
                case "--settle-ms" when index + 1 < args.Length:
                    if (!int.TryParse(args[++index], NumberStyles.None, CultureInfo.InvariantCulture, out var settle) || settle is < 0 or > 30000)
                        throw new ArgumentException("--settle-ms must be 0..30000.");
                    options.SettleMilliseconds = settle;
                    break;
                case "--script-timeout-seconds" or "--page-script-timeout-seconds" or "--max-execution-steps" or
                    "--max-loop-iterations" or "--max-timers" or "--max-page-image-pixels" or "--max-response-bytes" or
                    "--max-page-resources" or "--max-page-resource-bytes" when index + 1 < args.Length:
                    options.ApplyBudget(args[index], args[index + 1]);
                    index++;
                    break;
                case "--retry-on-budget":
                    options.RetryOnBudget = true;
                    break;
                case "--profile" when index + 1 < args.Length:
                    options.ProfilePath = args[++index];
                    break;
                case "--out" when index + 1 < args.Length:
                    options.Output = args[++index];
                    break;
                default:
                    throw new ArgumentException($"Unknown or incomplete option: {args[index]}");
            }
        }
        return options;
    }
}

internal sealed class PumpContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Thread _thread;
    private volatile bool _disposed;

    public PumpContext()
    {
        // Bundled JS often nests module factories deeply. Reserve stack just for the
        // isolated measurement thread; the interpreter's call and stack guards still apply.
        _thread = new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var (callback, state) in _queue.GetConsumingEnumerable())
                callback(state);
        }, 8 * 1024 * 1024) { IsBackground = true, Name = "ShoneHtml site compare context" };
        _thread.Start();
    }

    public override void Post(SendOrPostCallback callback, object? state)
    {
        if (_disposed) return;
        try { _queue.Add((callback, state)); }
        catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _queue.CompleteAdding(); } catch (ObjectDisposedException) { }
        if (Thread.CurrentThread != _thread) _thread.Join(TimeSpan.FromSeconds(1));
        // Deliberately keep the collection alive: an abandoned navigation may still be
        // draining the queue on the pump thread, and disposing it there crashes the process.
    }
}

internal sealed record RunBudgets(int MaximumPageResources, int MaximumPageResourceBytes, int MaximumResponseBytes,
    int MaximumPageImagePixels, int MaximumTimers, int MaximumExecutionSteps, int MaximumLoopIterations,
    int ScriptTimeoutSeconds, int PageScriptTimeoutSeconds);

internal sealed record ScriptErrorLocation(string Callback, string Signature, string? ScriptStack, string? PostMessageReceiverCategory);

internal sealed class SiteMetrics
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Url { get; set; } = "";
    public string Engine { get; set; } = "";
    public string Verdict { get; set; } = "";
    public string Status { get; set; } = "";
    public string? FinalAddress { get; set; }
    public string Title { get; set; } = "";
    public bool ChallengeMarkup { get; set; }
    public double ElapsedMs { get; set; }
    public double? DomContentLoadedMs { get; set; }
    public double? NavigationMs { get; set; }
    public double? SettleMs { get; set; }
    public int ScriptBudgetExceeded { get; set; }
    public int ScriptNonBudgetErrors { get; set; }
    public RunBudgets? Budgets { get; set; }
    public RunBudgets? InitialBudgets { get; set; }
    public RunBudgets? RetryBudgets { get; set; }
    public int BudgetAttempts { get; set; } = 1;
    public string? InitialVerdict { get; set; }
    public int? InitialTextChars { get; set; }
    public int? InitialLayoutItems { get; set; }
    public int InitialScriptBudgetExceeded { get; set; }
    public int InitialResourceBudgetFailures { get; set; }
    public bool BudgetEscalated { get; set; }
    public string? RetryStatus { get; set; }
    public int HttpStatus { get; set; }

    public int DomNodes { get; set; }
    public int Letters { get; set; }
    public string[] TopTags { get; set; } = [];

    public int ScriptCount { get; set; }
    public int ScriptErrors { get; set; }
    public int SiteScriptErrors { get; set; }
    public int ScriptErrorDistinct { get; set; }
    public Dictionary<string, int> ScriptErrorGroups { get; set; } = [];
    public Dictionary<string, int> ScriptErrorSources { get; set; } = [];
    public string[] ScriptErrorSamples { get; set; } = [];
    public ScriptErrorLocation[] ScriptErrorLocations { get; set; } = [];

    public int StyleElementCount { get; set; }
    public int StyleSheets { get; set; }
    public int ExternalSheetLoaded { get; set; }
    public int ExternalSheetFailed { get; set; }
    public int CssChars { get; set; }
    public int CssRuleApprox { get; set; }
    public int CssMediaApprox { get; set; }
    public int CssUrlApprox { get; set; }

    public bool Layout { get; set; }
    public double LayoutWidth { get; set; }
    public double LayoutHeight { get; set; }
    public int LayoutItems { get; set; }
    public int TextItems { get; set; }
    public int TextChars { get; set; }
    public int BackgroundItems { get; set; }
    public int BorderItems { get; set; }
    public int RadiusItems { get; set; }
    public int FixedItems { get; set; }
    public int ScrollRegions { get; set; }
    public int ImageItems { get; set; }
    public int ControlItems { get; set; }

    public int ImgCount { get; set; }
    public int ImgMissingSource { get; set; }
    public int ImgDeferred { get; set; }
    public int ImgEffectiveCount => ImgCount - ImgDeferred;
    public int ImgPending { get; set; }
    public double? FirstDeferredImageBoxTop { get; set; }
    public int ImgDecoded { get; set; }
    public int SvgInline { get; set; }
    public int SvgInlineWithGeometry { get; set; }
    public int SvgInlineRects { get; set; }
    public int SvgInlinePainted { get; set; }
    public int SvgInlineVisible { get; set; }
    public int SvgInlineAnimated { get; set; }
    public int SvgSmilElements { get; set; }
    public int SvgUnresolvedUses { get; set; }
    public int SvgImageCount { get; set; }
    public int SvgImageDecoded { get; set; }

    public int FramesAdvanced { get; set; }
    public double RenderTotalMs { get; set; }
    public double RenderMaxMs { get; set; }
    public int LongOwnerTasks { get; set; }
    public double OwnerTaskMaxMs { get; set; }
    public string? OwnerTaskMaxSource { get; set; }
    public int ObserverTasks { get; set; }
    public double ObserverTotalMs { get; set; }
    public double RafTotalMs { get; set; }
    public double FrameTimeMs { get; set; }
    public bool MinimumVirtualFrameTimeReached { get; set; }
    public bool VisualMetricsMeasured { get; set; }
    public bool MediaDomMeasured { get; set; }
    public int QuietFrames { get; set; }
    public long RafCallbacks { get; set; }
    public int PendingRaf { get; set; }
    public int CssAnimations { get; set; }
    public int WaapiAnimations { get; set; }
    public int CanvasFramesChanged { get; set; }
    public int CanvasFramesCompared { get; set; }
    public int CanvasCount { get; set; }
    public int CanvasPainted { get; set; }
    public int CanvasFinalPixelSnapshots { get; set; }
    public long CanvasLitPixels { get; set; }
    public int CanvasCandidates { get; set; }
    public int CanvasComparableSamples { get; set; }
    public long CanvasChangedPixels { get; set; }

    public int IframeCount { get; set; }
    public int VideoCount { get; set; }
    public int PostersWithAttribute { get; set; }
    public int PosterRequestAttempts { get; set; }
    public int InitialParserVideos { get; set; }
    public int NonInitialVideos { get; set; }
    public int? VideosPresentAtInitialScriptLoad { get; set; }
    public int PostersDecoded { get; set; }
    public int PostersPainted { get; set; }
    public string? VideoPlaybackMeasurement { get; set; }
    public int VideoFramesReady { get; set; }
    public int VideoFramesPainted { get; set; }

    public int ResourceFailures { get; set; }
    public int ResourceBudgetFailures { get; set; }
    public int ImageBudgetFailures { get; set; }
    public Dictionary<string, int> FailureKinds { get; set; } = [];
    public string[] FailureSamples { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<SiteMetrics>))]
internal sealed partial class JsonContext : JsonSerializerContext;

internal static class ProbePage
{
    // Each test runs in its own script block so one unsupported construct cannot suppress the rest.
    public static readonly (string Name, string Body)[] Tests =
    [
        ("es.let-const", "let a = 1; const b = 2; return a + b === 3;"),
        ("es.arrow", "var f = (x) => x * 2; return f(2) === 4;"),
        ("es.class-getter", "class A { constructor() { this.v = 1; } get x() { return this.v; } } return new A().x === 1;"),
        ("es.class-super", "class A { constructor() { this.v = 1; } } class B extends A { constructor() { super(); this.w = 2; } } var b = new B(); return b.v === 1 && b.w === 2;"),
        ("dom.symbol-key", "var s = Symbol('probe'); var o = {}; o[s] = 7; return o[s] === 7;"),
        ("es.split-regexp", "return 'a1b22c'.split(/\\d+/).join(',') === 'a,b,c';"),
        ("es.array-sort", "var a = [3, 1, 2]; a.sort(function(x, y) { return x - y; }); return a.join(',') === '1,2,3';"),
        ("es.fromCharCode", "return String.fromCharCode(65) === 'A';"),
        ("es.date-getters", "var d = new Date(2020, 0, 2); return d.getFullYear() === 2020 && d.getMonth() === 0 && d.getDate() === 2;"),
        ("es.template-literal", "var n = 2; return `v=` + n === 'v=2';"),
        ("es.template-interpolation", "var n = 2; return `v=${n}` === 'v=2';"),
        ("es.array-destructuring", "var arr = [1, 2]; var [a, b] = arr; return a + b === 3;"),
        ("es.object-destructuring", "var o = { c: 3 }; var { c } = o; return c === 3;"),
        ("es.spread", "var a = [1, 2]; return [...a, 3].length === 3;"),
        ("es.rest-params", "function f(...xs) { return xs.length; } return f(1, 2) === 2;"),
        ("es.object-spread", "var o = { a: 1 }; var p = { ...o, b: 2 }; return p.a === 1 && p.b === 2;"),
        ("es.optional-chain", "var o = null; return (o?.x) === undefined;"),
        ("es.nullish-coalescing", "var v = null; return (v ?? 5) === 5;"),
        ("es.generator-forof", "function* g() { yield 1; yield 2; } var s = 0; for (var v of g()) s += v; return s === 3;"),
        ("es.async-function", "async function f() { return 1; } return typeof f === 'function';"),
        ("es.proxy", "return typeof Proxy === 'function';"),
        ("es.symbol", "return Symbol('x').toString().indexOf('Symbol') === 0;"),
        ("es.map-set", "var m = new Map([[1, 2]]); var s = new Set([1, 1, 2]); return m.get(1) === 2 && s.size === 2;"),
        ("es.typed-array", "return new Uint8Array(4).length === 4 && new Float64Array(1)[0] === 0;"),
        ("es.clamped-array", "var a = new Uint8ClampedArray(1); a[0] = 300; return a[0] === 255;"),
        ("es.json", "return JSON.parse('{\"a\":[1]}').a[0] === 1;"),
        ("es.regex-named-group", "var m = /(?<y>\\d{4})/.exec('2026'); return !!m && !!m.groups && m.groups.y === '2026';"),
        ("es.regex-lookbehind", "return /(?<=a)b/.test('ab');"),
        ("es.intl", "return Intl.NumberFormat('zh-CN').format(1234).length > 0;"),
        ("es.bigint", "return typeof BigInt === 'function';"),
        ("es.promise", "return typeof Promise.resolve().then === 'function';"),
        ("dom.create-element", "return document.createElement('div').localName === 'div';"),
        ("dom.innerHTML", "var d = document.createElement('div'); d.innerHTML = '<b id=\"ib\">x</b>'; return d.querySelector('#ib').textContent === 'x';"),
        ("dom.querySelectorAll", "return document.querySelectorAll('body *').length > 0;"),
        ("dom.classList", "var d = document.createElement('div'); d.classList.add('a'); d.classList.toggle('a'); return !d.classList.contains('a');"),
        ("dom.dataset", "var d = document.createElement('div'); d.dataset.k = 'v'; return d.getAttribute('data-k') === 'v';"),
        ("dom.closest-matches", "var d = document.createElement('div'); var b = document.createElement('b'); d.appendChild(b); document.getElementById('report').appendChild(d); return b.closest('div') === d && b.matches('div b');"),
        ("dom.clone-fragment", "var f = document.createDocumentFragment(); f.appendChild(document.createElement('i')); var c = f.cloneNode(true); return c.childNodes.length === 1;"),
        ("dom.template-content", "var t = document.createElement('template'); t.innerHTML = '<i>t</i>'; return !!t.content && t.content.childNodes.length === 1;"),
        ("dom.custom-elements", "return typeof customElements === 'object' && typeof customElements.define === 'function';"),
        ("dom.shadow-dom", "var d = document.createElement('div'); var s = d.attachShadow({ mode: 'open' }); s.innerHTML = '<b>x</b>'; return s.querySelector('b').textContent === 'x';"),
        ("dom.mutation-observer", "return typeof MutationObserver === 'function';"),
        ("dom.domparser", "return new DOMParser().parseFromString('<p>x</p>', 'text/html').querySelector('p').textContent === 'x';"),
        ("dom.getBoundingClientRect", "return typeof document.body.getBoundingClientRect().width === 'number';"),
        ("dom.elementFromPoint", "return typeof document.elementFromPoint === 'function' && document.elementFromPoint(0, 0) !== undefined;"),
        ("dom.getComputedStyle", "return typeof getComputedStyle(document.body).display === 'string';"),
        ("dom.history-api", "history.replaceState({ a: 1 }, ''); return true;"),
        ("dom.event-dispatch", "var d = document.createElement('div'); var got = 0; d.addEventListener('x', function () { got = 1; }); d.dispatchEvent(new Event('x')); return got === 1;"),
        ("dom.custom-event-detail", "var d = document.createElement('div'); var got = 0; d.addEventListener('y', function (e) { got = e.detail.n; }); d.dispatchEvent(new CustomEvent('y', { detail: { n: 7 } })); return got === 7;"),
        ("dom.form-validation", "var i = document.createElement('input'); i.required = true; var f = document.createElement('form'); f.appendChild(i); return f.checkValidity() === false;"),
        ("css.supports", "return CSS.supports('display: grid') === true;"),
        ("css.supports-string", "return String(CSS.supports('display: grid')) === 'true';"),
        ("css.custom-property", "var d = document.createElement('div'); d.style.setProperty('--p', 'red'); return d.style.getPropertyValue('--p') === 'red';"),
        ("css.computed-color", "var d = document.createElement('div'); d.style.color = 'rgb(1, 2, 3)'; document.getElementById('report').appendChild(d); return getComputedStyle(d).color.replace(/\\s/g, '') === 'rgb(1,2,3)';"),
        ("css.match-media", "return typeof matchMedia('(min-width: 1px)').matches === 'boolean';"),
        ("css.insert-rule", "var s = document.createElement('style'); document.head.appendChild(s); s.sheet.insertRule('pre{outline:0}', 0); return true;"),
        ("svg.createElementNS", "var s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); return s.namespaceURI === 'http://www.w3.org/2000/svg';"),
        ("svg.path-totalLength", "var p = document.createElementNS('http://www.w3.org/2000/svg', 'path'); p.setAttribute('d', 'M0 0 L10 10'); return p.getTotalLength() > 0;"),
        ("svg.getBBox", "var s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); return typeof s.getBBox === 'function';"),
        ("svg.inline-append", "var s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); s.setAttribute('width', '40'); s.setAttribute('height', '40'); var r = document.createElementNS('http://www.w3.org/2000/svg', 'rect'); r.setAttribute('width', '20'); r.setAttribute('height', '20'); r.setAttribute('fill', '#123456'); s.appendChild(r); document.getElementById('report').appendChild(s); return document.getElementById('report').querySelector('svg rect') !== null;"),
        ("canvas.context2d", "return !!document.getElementById('cv').getContext('2d');"),
        ("canvas.fillRect-pixels", "var x = document.getElementById('cv').getContext('2d'); x.clearRect(0, 0, 8, 8); x.fillStyle = '#ff0000'; x.fillRect(0, 0, 2, 2); var d = x.getImageData(0, 0, 1, 1).data; return d[0] === 255 && d[3] === 255;"),
        ("canvas.path2d", "var x = document.getElementById('cv').getContext('2d'); var p = new Path2D(); p.rect(0, 0, 4, 4); x.fillStyle = '#00ff00'; x.fill(p); return x.getImageData(1, 1, 1, 1).data[1] === 255;"),
        ("canvas.gradient", "var x = document.getElementById('cv').getContext('2d'); var g = x.createLinearGradient(0, 0, 8, 0); g.addColorStop(0, '#000000'); g.addColorStop(1, '#ffffff'); return typeof g === 'object';"),
        ("canvas.measureText", "return document.getElementById('cv').getContext('2d').measureText('中').width > 0;"),
        ("canvas.toDataURL", "return document.getElementById('cv').toDataURL().indexOf('data:image/png') === 0;"),
        ("canvas.drawImage", "var c = document.getElementById('cv'); var x = c.getContext('2d'); x.drawImage(c, 0, 0); return true;"),
        ("canvas.putImageData", "var x = document.getElementById('cv').getContext('2d'); var img = x.createImageData(1, 1); img.data[1] = 128; img.data[3] = 255; x.putImageData(img, 0, 0); return x.getImageData(0, 0, 1, 1).data[1] === 128;"),
        ("canvas.save-restore", "var x = document.getElementById('cv').getContext('2d'); x.save(); x.translate(2, 0); x.restore(); return true;"),
        ("canvas.webgl", "return !!document.createElement('canvas').getContext('webgl');"),
        ("net.fetch", "return typeof fetch === 'function';"),
        ("net.xmlhttprequest", "return typeof XMLHttpRequest === 'function';"),
        ("net.url-searchparams", "return new URL('https://a.cn/p?q=1').searchParams.get('q') === '1';"),
        ("net.abortcontroller", "return typeof AbortController === 'function';"),
        ("net.headers", "return new Headers({ 'x-a': '1' }).get('x-a') === '1';"),
        ("net.response", "return typeof Response === 'function';"),
        ("net.localstorage", "localStorage.setItem('p', '1'); return localStorage.getItem('p') === '1';"),
        ("api.request-animation-frame", "return typeof requestAnimationFrame === 'function';"),
        ("api.performance-now", "return typeof performance.now() === 'number';"),
        ("api.set-timeout", "return typeof setTimeout === 'function';"),
        ("api.queue-microtask", "return typeof queueMicrotask === 'function';"),
        ("api.console", "return typeof console.log === 'function';"),
        ("api.navigator", "return typeof navigator.userAgent === 'string';"),
        ("api.websocket", "return typeof WebSocket === 'function';"),
        ("api.crypto", "return typeof crypto === 'object' && typeof crypto.getRandomValues === 'function';"),
        ("api.structured-clone", "return typeof structuredClone === 'function';")
    ];

    public static string Build()
    {
        var builder = new StringBuilder();
        builder.Append("<!doctype html><html><head><meta charset=\"utf-8\"><title>probe</title></head><body>");
        builder.Append("<h1>probe</h1><canvas id=\"cv\" width=\"8\" height=\"8\"></canvas><pre id=\"report\"></pre>");
        for (var index = 0; index < Tests.Length; index++)
        {
            builder.Append("<script>(function(){var v;try{v=(function(){").Append(Tests[index].Body)
                .Append("})()?'PASS':'FAIL';}catch(e){v='THROW:'+((e&&e.name)||'Error');}")
                .Append("document.getElementById('report').setAttribute('data-p").Append(index).Append("',v);})();</script>");
        }
        builder.Append("""
            <style>@keyframes pulse { from { opacity: .2 } to { opacity: 1 } }
            #pulse { width: 8px; height: 8px; background: green; animation: pulse 2s linear infinite }</style>
            <div id="pulse"></div><div id="fade" style="width:8px;height:8px;background:blue"></div>
            <svg width="32" height="16"><rect width="8" height="8" fill="red">
              <animate attributeName="opacity" from="0.2" to="1" dur="60s"/>
            </rect><use href="#missing"/></svg>
            <video width="16" height="16" poster="data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw=="></video>
            <video width="16" height="16" poster="data:image/gif;base64,aW52YWxpZA=="></video>
            <script>document.getElementById('fade').animate([{opacity:0},{opacity:1}],60000);</script>
            <script>(function(){var c=document.getElementById('cv').getContext('2d'), n=0;
              function draw(){ c.fillStyle = (++n % 2) ? '#ff0000' : '#0000ff'; c.fillRect(0,0,8,8); requestAnimationFrame(draw); }
              requestAnimationFrame(draw);
              setTimeout(function() {
                var late = document.createElement('canvas');
                late.width = late.height = 4;
                document.body.appendChild(late);
                var ctx = late.getContext('2d'), k = 0;
                function paint() {
                  ctx.fillStyle = (++k % 2) ? '#00ff00' : '#0000ff';
                  ctx.fillRect(0,0,4,4);
                  requestAnimationFrame(paint);
                }
                requestAnimationFrame(paint);
              }, 80);
            })();</script></body></html>
            """);
        return builder.ToString();
    }
}
