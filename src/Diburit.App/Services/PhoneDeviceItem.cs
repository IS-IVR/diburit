namespace Diburit.App.Services;

public sealed record PhoneDeviceItem(string Id, string Name)
{
    public override string ToString() => Name;
}
