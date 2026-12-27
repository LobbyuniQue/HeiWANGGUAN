using System;
using System.IO;
using System.Linq;

// Only editions distributed by this project may be replaced automatically.
// Matching the family or the file name alone is intentionally insufficient.
internal sealed class LegacyInstall
{
    internal const string Family="{D40510EB-12AB-4427-8852-D5A02A783FFC}";
    internal const string Component="{67CAB916-E587-4467-A86F-E3E3EF2685D0}";
    internal const string Binary="Windows网络工具.exe";
    internal readonly string Product,Version,Hash;
    private LegacyInstall(string product,string version,string hash)
    {
        Product=product;Version=version;Hash=hash;
    }
    private static readonly LegacyInstall[] Known={
        new LegacyInstall("{DA7048B5-2C62-49F4-A612-85F47CDF9E03}","3.0.0","D223D702ED5417A6251918D08D9F4597EF74ECFDB13A028FED4FCDC95508D975"),
        new LegacyInstall("{B2FE8063-A027-44CE-8F64-89A5D72E1CE4}","3.1.0","923A3EC9EE9D6EAA3705E269105DBE41A9C8FAEB1642BC242E1559CD0BA651D8"),
        new LegacyInstall("{3FBC008B-A0A2-4DC4-8711-D7DFEE0E022C}","3.2.0","0CCF089406946D5224F2616ABB24AABAD5F7385EB8455C10027BABC113D0CDD4"),
        new LegacyInstall("{A792460B-EB2C-4889-887B-86C77248DB86}","3.3.0","75644CB99FBBD6FCDE50F878A3692C7D51865234327AB8C65B9C9D5E3D66A9D2"),
        new LegacyInstall("{2815E04A-F658-4DDE-82A3-6DE599B98919}","3.9.9900","F96214E4CFEC7BB5BBFC140CD152011E031634C114BE032F931C25DCFDB26740"),
        new LegacyInstall("{539AFC89-4CB3-4108-B1CF-90EF8E124DB3}","3.9.9901","E9EB346CD17850699F7D9CE094BF6CE780642123238E00253F65E8E616DB3D74"),
        new LegacyInstall("{4B719994-8888-4FDB-AB49-999CB1953112}","3.9.9902","8B1B91688AE37AB75170964338E6075D7113772D07A647AF2D5B205DD2833963"),
        new LegacyInstall("{E9781DE4-EA89-49B0-A8D7-5A2A7BABC4FC}","4.0.0","A68D66D65AA90F7EA628586C52D65B5236414D491ACBA50484AE55A046BF4A02")
    };
    internal static LegacyInstall Match(string product,string version)
    {
        var found=Known.SingleOrDefault(p=>p.Product==product && p.Version==version);
        if(found==null)throw new InvalidDataException("检测到未收录的旧版安装，请先在 Windows 设置中核对版本。未替换旧程序。");
        return found;
    }
    internal static bool Approved(LegacyInstall installed,string consent)
    {
        return String.Equals(installed==null?"":installed.Product,consent,StringComparison.Ordinal);
    }
}
