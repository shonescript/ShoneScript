namespace ShoneHtml.SiteCompare;

internal sealed record Site(string Key, string Name, string Category, string Url);

internal static class SiteCatalog
{
    // Common mainland-China sites, spanning search, portal, e-commerce, social, video, tech,
    // government, map and travel — the mix a desktop browser must actually survive.
    public static readonly Site Default = new("awaui", "AwAUI", "C# UI界面", "https://awaui.com/");
    public static Site[] AllSites => [.. Sites, Default];

    public static readonly Site[] Sites =
    [
        new("arc", "UiArc", "UI组件", "https://uiarc.dev/"),
        new("ebtool", "易白", "测试", "https://ebtool.com/zh-CN/html5-test/"),
        new("h5test", "html5test", "测试", "https://html5test.com/"),
        new("fishbowl", "Toolshu Fishbowl", "示例", "https://toolshu.com/fishbowl"),
        new("baidu", "百度", "搜索", "https://www.baidu.com/"),
        new("sogou", "搜狗", "搜索", "https://www.sogou.com/"),
        new("bing-cn", "必应中国", "搜索", "https://cn.bing.com/"),
        new("qq", "腾讯网", "门户", "https://www.qq.com/"),
        new("sina", "新浪", "门户", "https://www.sina.com.cn/"),
        new("netease", "网易", "门户", "https://www.163.com/"),
        new("sohu", "搜狐", "门户", "https://www.sohu.com/"),
        new("ifeng", "凤凰网", "门户", "https://www.ifeng.com/"),
        new("gov", "中国政府网", "政务", "https://www.gov.cn/"),
        new("hainan-tax", "海南电子税务局", "政务", "https://etax.hainan.chinatax.gov.cn:8443/"),
        new("taobao", "淘宝", "电商", "https://www.taobao.com/"),
        new("jd", "京东", "电商", "https://www.jd.com/"),
        new("tmall", "天猫", "电商", "https://www.tmall.com/"),
        new("pinduoduo", "拼多多", "电商", "https://www.pinduoduo.com/"),
        new("meituan", "美团", "生活", "https://www.meituan.com/"),
        new("dianping", "大众点评", "生活", "https://www.dianping.com/"),
        new("ctrip", "携程", "旅行", "https://www.ctrip.com/"),
        new("amap", "高德地图", "地图", "https://www.amap.com/"),
        new("12306", "中国铁路12306", "出行", "https://www.12306.cn/"),
        new("zhihu", "知乎", "社区", "https://www.zhihu.com/"),
        new("weibo", "微博", "社交", "https://weibo.com/"),
        new("douban", "豆瓣", "社区", "https://www.douban.com/"),
        new("xiaohongshu", "小红书", "社交", "https://www.xiaohongshu.com/"),
        new("bilibili", "哔哩哔哩", "视频", "https://www.bilibili.com/"),
        new("iqiyi", "爱奇艺", "视频", "https://www.iqiyi.com/"),
        new("youku", "优酷", "视频", "https://www.youku.com/"),
        new("kuaishou", "快手", "视频", "https://www.kuaishou.com/"),
        new("toutiao", "今日头条", "资讯", "https://www.toutiao.com/"),
        new("csdn", "CSDN", "技术", "https://www.csdn.net/"),
        new("juejin", "掘金", "技术", "https://juejin.cn/"),
        new("cnblogs", "博客园", "技术", "https://www.cnblogs.com/"),
        new("gitee", "Gitee", "技术", "https://gitee.com/"),
        new("aliyun", "阿里云", "云服务", "https://www.aliyun.com/"),
        new("etax", "海南电子税务局", "政务", "http://127.0.0.1:8899/")
    ];
}
