using AwAUI.UI;
using ComboBox = AwAUI.Controls.ComboBox;

namespace ShoneHtml.AwAUI;

internal sealed partial class AddressBar : Component
{
    static Site[] Sites = [new("cnblogs", "博客园", "技术", "https://www.cnblogs.com/")];
    public State<string> Address { get; set; } = null!;
    public Action Navigate { get; set; } = null!;

    internal AddressBar(params Site[] sites)
    {
        Sites = sites;
    }

    protected override Node Build()
    {
        var address = Address.Value;
        return new Div
        {
            Style = "flex: 1; min-width: 320px; display: flex; align-items: center; gap: 4px;",
            Children =
            [
                new Input
                {
                    Id = "address-bar",
                    Style = "flex: 1; min-width: 0; color: black;",
                    Value = address,
                    Placeholder = "输入网址或域名",
                    OnInput = input => Address.Value = input.Value ?? "",
                    OnSubmit = _ => Navigate()
                },
                new ComboBox
                {
                    Id = "common-sites",
                    ItemsSource = Sites,
                    ItemText = static item => ((Site)item!).Name,
                    SelectedIndex = Array.FindIndex(Sites, site => site.Url == address),
                    Placeholder = "常用网站",
                    Style = "width: 148px;",
                    SelectedIndexChanged = SelectSite
                }
            ]
        };
    }

    private void SelectSite(int index)
    {
        if ((uint)index >= (uint)Sites.Length) return;
        Address.Value = Sites[index].Url;
        Navigate();
    }
}
