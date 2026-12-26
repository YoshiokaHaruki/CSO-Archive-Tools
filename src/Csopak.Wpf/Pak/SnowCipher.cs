// Generated from the original GPL-3.0 cso-pak SnowCipher implementation.
// The cipher has been mechanically translated to managed C#; validate with PAK vectors.
using System.Buffers.Binary;

namespace Csopak.Wpf.Pak;

public sealed class SnowCipher
{
    private readonly uint[] _state = new uint[20];
    private readonly uint[] _buffer = new uint[16];
    private uint _blocksAvailable = 16;

    private static readonly uint[] MulA =
    [
        0x00000000u, 0xE19FCF13u, 0x6B973726u, 0x8A08F835u, 0xD6876E4Cu, 0x3718A15Fu,
        0xBD10596Au, 0x5C8F9679u, 0x05A7DC98u, 0xE438138Bu, 0x6E30EBBEu, 0x8FAF24ADu,
        0xD320B2D4u, 0x32BF7DC7u, 0xB8B785F2u, 0x59284AE1u, 0x0AE71199u, 0xEB78DE8Au,
        0x617026BFu, 0x80EFE9ACu, 0xDC607FD5u, 0x3DFFB0C6u, 0xB7F748F3u, 0x566887E0u,
        0x0F40CD01u, 0xEEDF0212u, 0x64D7FA27u, 0x85483534u, 0xD9C7A34Du, 0x38586C5Eu,
        0xB250946Bu, 0x53CF5B78u, 0x1467229Bu, 0xF5F8ED88u, 0x7FF015BDu, 0x9E6FDAAEu,
        0xC2E04CD7u, 0x237F83C4u, 0xA9777BF1u, 0x48E8B4E2u, 0x11C0FE03u, 0xF05F3110u,
        0x7A57C925u, 0x9BC80636u, 0xC747904Fu, 0x26D85F5Cu, 0xACD0A769u, 0x4D4F687Au,
        0x1E803302u, 0xFF1FFC11u, 0x75170424u, 0x9488CB37u, 0xC8075D4Eu, 0x2998925Du,
        0xA3906A68u, 0x420FA57Bu, 0x1B27EF9Au, 0xFAB82089u, 0x70B0D8BCu, 0x912F17AFu,
        0xCDA081D6u, 0x2C3F4EC5u, 0xA637B6F0u, 0x47A879E3u, 0x28CE449Fu, 0xC9518B8Cu,
        0x435973B9u, 0xA2C6BCAAu, 0xFE492AD3u, 0x1FD6E5C0u, 0x95DE1DF5u, 0x7441D2E6u,
        0x2D699807u, 0xCCF65714u, 0x46FEAF21u, 0xA7616032u, 0xFBEEF64Bu, 0x1A713958u,
        0x9079C16Du, 0x71E60E7Eu, 0x22295506u, 0xC3B69A15u, 0x49BE6220u, 0xA821AD33u,
        0xF4AE3B4Au, 0x1531F459u, 0x9F390C6Cu, 0x7EA6C37Fu, 0x278E899Eu, 0xC611468Du,
        0x4C19BEB8u, 0xAD8671ABu, 0xF109E7D2u, 0x109628C1u, 0x9A9ED0F4u, 0x7B011FE7u,
        0x3CA96604u, 0xDD36A917u, 0x573E5122u, 0xB6A19E31u, 0xEA2E0848u, 0x0BB1C75Bu,
        0x81B93F6Eu, 0x6026F07Du, 0x390EBA9Cu, 0xD891758Fu, 0x52998DBAu, 0xB30642A9u,
        0xEF89D4D0u, 0x0E161BC3u, 0x841EE3F6u, 0x65812CE5u, 0x364E779Du, 0xD7D1B88Eu,
        0x5DD940BBu, 0xBC468FA8u, 0xE0C919D1u, 0x0156D6C2u, 0x8B5E2EF7u, 0x6AC1E1E4u,
        0x33E9AB05u, 0xD2766416u, 0x587E9C23u, 0xB9E15330u, 0xE56EC549u, 0x04F10A5Au,
        0x8EF9F26Fu, 0x6F663D7Cu, 0x50358897u, 0xB1AA4784u, 0x3BA2BFB1u, 0xDA3D70A2u,
        0x86B2E6DBu, 0x672D29C8u, 0xED25D1FDu, 0x0CBA1EEEu, 0x5592540Fu, 0xB40D9B1Cu,
        0x3E056329u, 0xDF9AAC3Au, 0x83153A43u, 0x628AF550u, 0xE8820D65u, 0x091DC276u,
        0x5AD2990Eu, 0xBB4D561Du, 0x3145AE28u, 0xD0DA613Bu, 0x8C55F742u, 0x6DCA3851u,
        0xE7C2C064u, 0x065D0F77u, 0x5F754596u, 0xBEEA8A85u, 0x34E272B0u, 0xD57DBDA3u,
        0x89F22BDAu, 0x686DE4C9u, 0xE2651CFCu, 0x03FAD3EFu, 0x4452AA0Cu, 0xA5CD651Fu,
        0x2FC59D2Au, 0xCE5A5239u, 0x92D5C440u, 0x734A0B53u, 0xF942F366u, 0x18DD3C75u,
        0x41F57694u, 0xA06AB987u, 0x2A6241B2u, 0xCBFD8EA1u, 0x977218D8u, 0x76EDD7CBu,
        0xFCE52FFEu, 0x1D7AE0EDu, 0x4EB5BB95u, 0xAF2A7486u, 0x25228CB3u, 0xC4BD43A0u,
        0x9832D5D9u, 0x79AD1ACAu, 0xF3A5E2FFu, 0x123A2DECu, 0x4B12670Du, 0xAA8DA81Eu,
        0x2085502Bu, 0xC11A9F38u, 0x9D950941u, 0x7C0AC652u, 0xF6023E67u, 0x179DF174u,
        0x78FBCC08u, 0x9964031Bu, 0x136CFB2Eu, 0xF2F3343Du, 0xAE7CA244u, 0x4FE36D57u,
        0xC5EB9562u, 0x24745A71u, 0x7D5C1090u, 0x9CC3DF83u, 0x16CB27B6u, 0xF754E8A5u,
        0xABDB7EDCu, 0x4A44B1CFu, 0xC04C49FAu, 0x21D386E9u, 0x721CDD91u, 0x93831282u,
        0x198BEAB7u, 0xF81425A4u, 0xA49BB3DDu, 0x45047CCEu, 0xCF0C84FBu, 0x2E934BE8u,
        0x77BB0109u, 0x9624CE1Au, 0x1C2C362Fu, 0xFDB3F93Cu, 0xA13C6F45u, 0x40A3A056u,
        0xCAAB5863u, 0x2B349770u, 0x6C9CEE93u, 0x8D032180u, 0x070BD9B5u, 0xE69416A6u,
        0xBA1B80DFu, 0x5B844FCCu, 0xD18CB7F9u, 0x301378EAu, 0x693B320Bu, 0x88A4FD18u,
        0x02AC052Du, 0xE333CA3Eu, 0xBFBC5C47u, 0x5E239354u, 0xD42B6B61u, 0x35B4A472u,
        0x667BFF0Au, 0x87E43019u, 0x0DECC82Cu, 0xEC73073Fu, 0xB0FC9146u, 0x51635E55u,
        0xDB6BA660u, 0x3AF46973u, 0x63DC2392u, 0x8243EC81u, 0x084B14B4u, 0xE9D4DBA7u,
        0xB55B4DDEu, 0x54C482CDu, 0xDECC7AF8u, 0x3F53B5EBu
    ];

    private static readonly uint[] DivA =
    [
        0x00000000u, 0x180F40CDu, 0x301E8033u, 0x2811C0FEu, 0x603CA966u, 0x7833E9ABu,
        0x50222955u, 0x482D6998u, 0xC078FBCCu, 0xD877BB01u, 0xF0667BFFu, 0xE8693B32u,
        0xA04452AAu, 0xB84B1267u, 0x905AD299u, 0x88559254u, 0x29F05F31u, 0x31FF1FFCu,
        0x19EEDF02u, 0x01E19FCFu, 0x49CCF657u, 0x51C3B69Au, 0x79D27664u, 0x61DD36A9u,
        0xE988A4FDu, 0xF187E430u, 0xD99624CEu, 0xC1996403u, 0x89B40D9Bu, 0x91BB4D56u,
        0xB9AA8DA8u, 0xA1A5CD65u, 0x5249BE62u, 0x4A46FEAFu, 0x62573E51u, 0x7A587E9Cu,
        0x32751704u, 0x2A7A57C9u, 0x026B9737u, 0x1A64D7FAu, 0x923145AEu, 0x8A3E0563u,
        0xA22FC59Du, 0xBA208550u, 0xF20DECC8u, 0xEA02AC05u, 0xC2136CFBu, 0xDA1C2C36u,
        0x7BB9E153u, 0x63B6A19Eu, 0x4BA76160u, 0x53A821ADu, 0x1B854835u, 0x038A08F8u,
        0x2B9BC806u, 0x339488CBu, 0xBBC11A9Fu, 0xA3CE5A52u, 0x8BDF9AACu, 0x93D0DA61u,
        0xDBFDB3F9u, 0xC3F2F334u, 0xEBE333CAu, 0xF3EC7307u, 0xA492D5C4u, 0xBC9D9509u,
        0x948C55F7u, 0x8C83153Au, 0xC4AE7CA2u, 0xDCA13C6Fu, 0xF4B0FC91u, 0xECBFBC5Cu,
        0x64EA2E08u, 0x7CE56EC5u, 0x54F4AE3Bu, 0x4CFBEEF6u, 0x04D6876Eu, 0x1CD9C7A3u,
        0x34C8075Du, 0x2CC74790u, 0x8D628AF5u, 0x956DCA38u, 0xBD7C0AC6u, 0xA5734A0Bu,
        0xED5E2393u, 0xF551635Eu, 0xDD40A3A0u, 0xC54FE36Du, 0x4D1A7139u, 0x551531F4u,
        0x7D04F10Au, 0x650BB1C7u, 0x2D26D85Fu, 0x35299892u, 0x1D38586Cu, 0x053718A1u,
        0xF6DB6BA6u, 0xEED42B6Bu, 0xC6C5EB95u, 0xDECAAB58u, 0x96E7C2C0u, 0x8EE8820Du,
        0xA6F942F3u, 0xBEF6023Eu, 0x36A3906Au, 0x2EACD0A7u, 0x06BD1059u, 0x1EB25094u,
        0x569F390Cu, 0x4E9079C1u, 0x6681B93Fu, 0x7E8EF9F2u, 0xDF2B3497u, 0xC724745Au,
        0xEF35B4A4u, 0xF73AF469u, 0xBF179DF1u, 0xA718DD3Cu, 0x8F091DC2u, 0x97065D0Fu,
        0x1F53CF5Bu, 0x075C8F96u, 0x2F4D4F68u, 0x37420FA5u, 0x7F6F663Du, 0x676026F0u,
        0x4F71E60Eu, 0x577EA6C3u, 0xE18D0321u, 0xF98243ECu, 0xD1938312u, 0xC99CC3DFu,
        0x81B1AA47u, 0x99BEEA8Au, 0xB1AF2A74u, 0xA9A06AB9u, 0x21F5F8EDu, 0x39FAB820u,
        0x11EB78DEu, 0x09E43813u, 0x41C9518Bu, 0x59C61146u, 0x71D7D1B8u, 0x69D89175u,
        0xC87D5C10u, 0xD0721CDDu, 0xF863DC23u, 0xE06C9CEEu, 0xA841F576u, 0xB04EB5BBu,
        0x985F7545u, 0x80503588u, 0x0805A7DCu, 0x100AE711u, 0x381B27EFu, 0x20146722u,
        0x68390EBAu, 0x70364E77u, 0x58278E89u, 0x4028CE44u, 0xB3C4BD43u, 0xABCBFD8Eu,
        0x83DA3D70u, 0x9BD57DBDu, 0xD3F81425u, 0xCBF754E8u, 0xE3E69416u, 0xFBE9D4DBu,
        0x73BC468Fu, 0x6BB30642u, 0x43A2C6BCu, 0x5BAD8671u, 0x1380EFE9u, 0x0B8FAF24u,
        0x239E6FDAu, 0x3B912F17u, 0x9A34E272u, 0x823BA2BFu, 0xAA2A6241u, 0xB225228Cu,
        0xFA084B14u, 0xE2070BD9u, 0xCA16CB27u, 0xD2198BEAu, 0x5A4C19BEu, 0x42435973u,
        0x6A52998Du, 0x725DD940u, 0x3A70B0D8u, 0x227FF015u, 0x0A6E30EBu, 0x12617026u,
        0x451FD6E5u, 0x5D109628u, 0x750156D6u, 0x6D0E161Bu, 0x25237F83u, 0x3D2C3F4Eu,
        0x153DFFB0u, 0x0D32BF7Du, 0x85672D29u, 0x9D686DE4u, 0xB579AD1Au, 0xAD76EDD7u,
        0xE55B844Fu, 0xFD54C482u, 0xD545047Cu, 0xCD4A44B1u, 0x6CEF89D4u, 0x74E0C919u,
        0x5CF109E7u, 0x44FE492Au, 0x0CD320B2u, 0x14DC607Fu, 0x3CCDA081u, 0x24C2E04Cu,
        0xAC977218u, 0xB49832D5u, 0x9C89F22Bu, 0x8486B2E6u, 0xCCABDB7Eu, 0xD4A49BB3u,
        0xFCB55B4Du, 0xE4BA1B80u, 0x17566887u, 0x0F59284Au, 0x2748E8B4u, 0x3F47A879u,
        0x776AC1E1u, 0x6F65812Cu, 0x477441D2u, 0x5F7B011Fu, 0xD72E934Bu, 0xCF21D386u,
        0xE7301378u, 0xFF3F53B5u, 0xB7123A2Du, 0xAF1D7AE0u, 0x870CBA1Eu, 0x9F03FAD3u,
        0x3EA637B6u, 0x26A9777Bu, 0x0EB8B785u, 0x16B7F748u, 0x5E9A9ED0u, 0x4695DE1Du,
        0x6E841EE3u, 0x768B5E2Eu, 0xFEDECC7Au, 0xE6D18CB7u, 0xCEC04C49u, 0xD6CF0C84u,
        0x9EE2651Cu, 0x86ED25D1u, 0xAEFCE52Fu, 0xB6F3A5E2u
    ];

    private static readonly uint[] Rijndael0 =
    [
        0xA56363C6u, 0x847C7CF8u, 0x997777EEu, 0x8D7B7BF6u, 0x0DF2F2FFu, 0xBD6B6BD6u,
        0xB16F6FDEu, 0x54C5C591u, 0x50303060u, 0x03010102u, 0xA96767CEu, 0x7D2B2B56u,
        0x19FEFEE7u, 0x62D7D7B5u, 0xE6ABAB4Du, 0x9A7676ECu, 0x45CACA8Fu, 0x9D82821Fu,
        0x40C9C989u, 0x877D7DFAu, 0x15FAFAEFu, 0xEB5959B2u, 0xC947478Eu, 0x0BF0F0FBu,
        0xECADAD41u, 0x67D4D4B3u, 0xFDA2A25Fu, 0xEAAFAF45u, 0xBF9C9C23u, 0xF7A4A453u,
        0x967272E4u, 0x5BC0C09Bu, 0xC2B7B775u, 0x1CFDFDE1u, 0xAE93933Du, 0x6A26264Cu,
        0x5A36366Cu, 0x413F3F7Eu, 0x02F7F7F5u, 0x4FCCCC83u, 0x5C343468u, 0xF4A5A551u,
        0x34E5E5D1u, 0x08F1F1F9u, 0x937171E2u, 0x73D8D8ABu, 0x53313162u, 0x3F15152Au,
        0x0C040408u, 0x52C7C795u, 0x65232346u, 0x5EC3C39Du, 0x28181830u, 0xA1969637u,
        0x0F05050Au, 0xB59A9A2Fu, 0x0907070Eu, 0x36121224u, 0x9B80801Bu, 0x3DE2E2DFu,
        0x26EBEBCDu, 0x6927274Eu, 0xCDB2B27Fu, 0x9F7575EAu, 0x1B090912u, 0x9E83831Du,
        0x742C2C58u, 0x2E1A1A34u, 0x2D1B1B36u, 0xB26E6EDCu, 0xEE5A5AB4u, 0xFBA0A05Bu,
        0xF65252A4u, 0x4D3B3B76u, 0x61D6D6B7u, 0xCEB3B37Du, 0x7B292952u, 0x3EE3E3DDu,
        0x712F2F5Eu, 0x97848413u, 0xF55353A6u, 0x68D1D1B9u, 0x00000000u, 0x2CEDEDC1u,
        0x60202040u, 0x1FFCFCE3u, 0xC8B1B179u, 0xED5B5BB6u, 0xBE6A6AD4u, 0x46CBCB8Du,
        0xD9BEBE67u, 0x4B393972u, 0xDE4A4A94u, 0xD44C4C98u, 0xE85858B0u, 0x4ACFCF85u,
        0x6BD0D0BBu, 0x2AEFEFC5u, 0xE5AAAA4Fu, 0x16FBFBEDu, 0xC5434386u, 0xD74D4D9Au,
        0x55333366u, 0x94858511u, 0xCF45458Au, 0x10F9F9E9u, 0x06020204u, 0x817F7FFEu,
        0xF05050A0u, 0x443C3C78u, 0xBA9F9F25u, 0xE3A8A84Bu, 0xF35151A2u, 0xFEA3A35Du,
        0xC0404080u, 0x8A8F8F05u, 0xAD92923Fu, 0xBC9D9D21u, 0x48383870u, 0x04F5F5F1u,
        0xDFBCBC63u, 0xC1B6B677u, 0x75DADAAFu, 0x63212142u, 0x30101020u, 0x1AFFFFE5u,
        0x0EF3F3FDu, 0x6DD2D2BFu, 0x4CCDCD81u, 0x140C0C18u, 0x35131326u, 0x2FECECC3u,
        0xE15F5FBEu, 0xA2979735u, 0xCC444488u, 0x3917172Eu, 0x57C4C493u, 0xF2A7A755u,
        0x827E7EFCu, 0x473D3D7Au, 0xAC6464C8u, 0xE75D5DBAu, 0x2B191932u, 0x957373E6u,
        0xA06060C0u, 0x98818119u, 0xD14F4F9Eu, 0x7FDCDCA3u, 0x66222244u, 0x7E2A2A54u,
        0xAB90903Bu, 0x8388880Bu, 0xCA46468Cu, 0x29EEEEC7u, 0xD3B8B86Bu, 0x3C141428u,
        0x79DEDEA7u, 0xE25E5EBCu, 0x1D0B0B16u, 0x76DBDBADu, 0x3BE0E0DBu, 0x56323264u,
        0x4E3A3A74u, 0x1E0A0A14u, 0xDB494992u, 0x0A06060Cu, 0x6C242448u, 0xE45C5CB8u,
        0x5DC2C29Fu, 0x6ED3D3BDu, 0xEFACAC43u, 0xA66262C4u, 0xA8919139u, 0xA4959531u,
        0x37E4E4D3u, 0x8B7979F2u, 0x32E7E7D5u, 0x43C8C88Bu, 0x5937376Eu, 0xB76D6DDAu,
        0x8C8D8D01u, 0x64D5D5B1u, 0xD24E4E9Cu, 0xE0A9A949u, 0xB46C6CD8u, 0xFA5656ACu,
        0x07F4F4F3u, 0x25EAEACFu, 0xAF6565CAu, 0x8E7A7AF4u, 0xE9AEAE47u, 0x18080810u,
        0xD5BABA6Fu, 0x887878F0u, 0x6F25254Au, 0x722E2E5Cu, 0x241C1C38u, 0xF1A6A657u,
        0xC7B4B473u, 0x51C6C697u, 0x23E8E8CBu, 0x7CDDDDA1u, 0x9C7474E8u, 0x211F1F3Eu,
        0xDD4B4B96u, 0xDCBDBD61u, 0x868B8B0Du, 0x858A8A0Fu, 0x907070E0u, 0x423E3E7Cu,
        0xC4B5B571u, 0xAA6666CCu, 0xD8484890u, 0x05030306u, 0x01F6F6F7u, 0x120E0E1Cu,
        0xA36161C2u, 0x5F35356Au, 0xF95757AEu, 0xD0B9B969u, 0x91868617u, 0x58C1C199u,
        0x271D1D3Au, 0xB99E9E27u, 0x38E1E1D9u, 0x13F8F8EBu, 0xB398982Bu, 0x33111122u,
        0xBB6969D2u, 0x70D9D9A9u, 0x898E8E07u, 0xA7949433u, 0xB69B9B2Du, 0x221E1E3Cu,
        0x92878715u, 0x20E9E9C9u, 0x49CECE87u, 0xFF5555AAu, 0x78282850u, 0x7ADFDFA5u,
        0x8F8C8C03u, 0xF8A1A159u, 0x80898909u, 0x170D0D1Au, 0xDABFBF65u, 0x31E6E6D7u,
        0xC6424284u, 0xB86868D0u, 0xC3414182u, 0xB0999929u, 0x772D2D5Au, 0x110F0F1Eu,
        0xCBB0B07Bu, 0xFC5454A8u, 0xD6BBBB6Du, 0x3A16162Cu
    ];

    private static readonly uint[] Rijndael1 =
    [
        0x6363C6A5u, 0x7C7CF884u, 0x7777EE99u, 0x7B7BF68Du, 0xF2F2FF0Du, 0x6B6BD6BDu,
        0x6F6FDEB1u, 0xC5C59154u, 0x30306050u, 0x01010203u, 0x6767CEA9u, 0x2B2B567Du,
        0xFEFEE719u, 0xD7D7B562u, 0xABAB4DE6u, 0x7676EC9Au, 0xCACA8F45u, 0x82821F9Du,
        0xC9C98940u, 0x7D7DFA87u, 0xFAFAEF15u, 0x5959B2EBu, 0x47478EC9u, 0xF0F0FB0Bu,
        0xADAD41ECu, 0xD4D4B367u, 0xA2A25FFDu, 0xAFAF45EAu, 0x9C9C23BFu, 0xA4A453F7u,
        0x7272E496u, 0xC0C09B5Bu, 0xB7B775C2u, 0xFDFDE11Cu, 0x93933DAEu, 0x26264C6Au,
        0x36366C5Au, 0x3F3F7E41u, 0xF7F7F502u, 0xCCCC834Fu, 0x3434685Cu, 0xA5A551F4u,
        0xE5E5D134u, 0xF1F1F908u, 0x7171E293u, 0xD8D8AB73u, 0x31316253u, 0x15152A3Fu,
        0x0404080Cu, 0xC7C79552u, 0x23234665u, 0xC3C39D5Eu, 0x18183028u, 0x969637A1u,
        0x05050A0Fu, 0x9A9A2FB5u, 0x07070E09u, 0x12122436u, 0x80801B9Bu, 0xE2E2DF3Du,
        0xEBEBCD26u, 0x27274E69u, 0xB2B27FCDu, 0x7575EA9Fu, 0x0909121Bu, 0x83831D9Eu,
        0x2C2C5874u, 0x1A1A342Eu, 0x1B1B362Du, 0x6E6EDCB2u, 0x5A5AB4EEu, 0xA0A05BFBu,
        0x5252A4F6u, 0x3B3B764Du, 0xD6D6B761u, 0xB3B37DCEu, 0x2929527Bu, 0xE3E3DD3Eu,
        0x2F2F5E71u, 0x84841397u, 0x5353A6F5u, 0xD1D1B968u, 0x00000000u, 0xEDEDC12Cu,
        0x20204060u, 0xFCFCE31Fu, 0xB1B179C8u, 0x5B5BB6EDu, 0x6A6AD4BEu, 0xCBCB8D46u,
        0xBEBE67D9u, 0x3939724Bu, 0x4A4A94DEu, 0x4C4C98D4u, 0x5858B0E8u, 0xCFCF854Au,
        0xD0D0BB6Bu, 0xEFEFC52Au, 0xAAAA4FE5u, 0xFBFBED16u, 0x434386C5u, 0x4D4D9AD7u,
        0x33336655u, 0x85851194u, 0x45458ACFu, 0xF9F9E910u, 0x02020406u, 0x7F7FFE81u,
        0x5050A0F0u, 0x3C3C7844u, 0x9F9F25BAu, 0xA8A84BE3u, 0x5151A2F3u, 0xA3A35DFEu,
        0x404080C0u, 0x8F8F058Au, 0x92923FADu, 0x9D9D21BCu, 0x38387048u, 0xF5F5F104u,
        0xBCBC63DFu, 0xB6B677C1u, 0xDADAAF75u, 0x21214263u, 0x10102030u, 0xFFFFE51Au,
        0xF3F3FD0Eu, 0xD2D2BF6Du, 0xCDCD814Cu, 0x0C0C1814u, 0x13132635u, 0xECECC32Fu,
        0x5F5FBEE1u, 0x979735A2u, 0x444488CCu, 0x17172E39u, 0xC4C49357u, 0xA7A755F2u,
        0x7E7EFC82u, 0x3D3D7A47u, 0x6464C8ACu, 0x5D5DBAE7u, 0x1919322Bu, 0x7373E695u,
        0x6060C0A0u, 0x81811998u, 0x4F4F9ED1u, 0xDCDCA37Fu, 0x22224466u, 0x2A2A547Eu,
        0x90903BABu, 0x88880B83u, 0x46468CCAu, 0xEEEEC729u, 0xB8B86BD3u, 0x1414283Cu,
        0xDEDEA779u, 0x5E5EBCE2u, 0x0B0B161Du, 0xDBDBAD76u, 0xE0E0DB3Bu, 0x32326456u,
        0x3A3A744Eu, 0x0A0A141Eu, 0x494992DBu, 0x06060C0Au, 0x2424486Cu, 0x5C5CB8E4u,
        0xC2C29F5Du, 0xD3D3BD6Eu, 0xACAC43EFu, 0x6262C4A6u, 0x919139A8u, 0x959531A4u,
        0xE4E4D337u, 0x7979F28Bu, 0xE7E7D532u, 0xC8C88B43u, 0x37376E59u, 0x6D6DDAB7u,
        0x8D8D018Cu, 0xD5D5B164u, 0x4E4E9CD2u, 0xA9A949E0u, 0x6C6CD8B4u, 0x5656ACFAu,
        0xF4F4F307u, 0xEAEACF25u, 0x6565CAAFu, 0x7A7AF48Eu, 0xAEAE47E9u, 0x08081018u,
        0xBABA6FD5u, 0x7878F088u, 0x25254A6Fu, 0x2E2E5C72u, 0x1C1C3824u, 0xA6A657F1u,
        0xB4B473C7u, 0xC6C69751u, 0xE8E8CB23u, 0xDDDDA17Cu, 0x7474E89Cu, 0x1F1F3E21u,
        0x4B4B96DDu, 0xBDBD61DCu, 0x8B8B0D86u, 0x8A8A0F85u, 0x7070E090u, 0x3E3E7C42u,
        0xB5B571C4u, 0x6666CCAAu, 0x484890D8u, 0x03030605u, 0xF6F6F701u, 0x0E0E1C12u,
        0x6161C2A3u, 0x35356A5Fu, 0x5757AEF9u, 0xB9B969D0u, 0x86861791u, 0xC1C19958u,
        0x1D1D3A27u, 0x9E9E27B9u, 0xE1E1D938u, 0xF8F8EB13u, 0x98982BB3u, 0x11112233u,
        0x6969D2BBu, 0xD9D9A970u, 0x8E8E0789u, 0x949433A7u, 0x9B9B2DB6u, 0x1E1E3C22u,
        0x87871592u, 0xE9E9C920u, 0xCECE8749u, 0x5555AAFFu, 0x28285078u, 0xDFDFA57Au,
        0x8C8C038Fu, 0xA1A159F8u, 0x89890980u, 0x0D0D1A17u, 0xBFBF65DAu, 0xE6E6D731u,
        0x424284C6u, 0x6868D0B8u, 0x414182C3u, 0x999929B0u, 0x2D2D5A77u, 0x0F0F1E11u,
        0xB0B07BCBu, 0x5454A8FCu, 0xBBBB6DD6u, 0x16162C3Au
    ];

    private static readonly uint[] Rijndael2 =
    [
        0x63C6A563u, 0x7CF8847Cu, 0x77EE9977u, 0x7BF68D7Bu, 0xF2FF0DF2u, 0x6BD6BD6Bu,
        0x6FDEB16Fu, 0xC59154C5u, 0x30605030u, 0x01020301u, 0x67CEA967u, 0x2B567D2Bu,
        0xFEE719FEu, 0xD7B562D7u, 0xAB4DE6ABu, 0x76EC9A76u, 0xCA8F45CAu, 0x821F9D82u,
        0xC98940C9u, 0x7DFA877Du, 0xFAEF15FAu, 0x59B2EB59u, 0x478EC947u, 0xF0FB0BF0u,
        0xAD41ECADu, 0xD4B367D4u, 0xA25FFDA2u, 0xAF45EAAFu, 0x9C23BF9Cu, 0xA453F7A4u,
        0x72E49672u, 0xC09B5BC0u, 0xB775C2B7u, 0xFDE11CFDu, 0x933DAE93u, 0x264C6A26u,
        0x366C5A36u, 0x3F7E413Fu, 0xF7F502F7u, 0xCC834FCCu, 0x34685C34u, 0xA551F4A5u,
        0xE5D134E5u, 0xF1F908F1u, 0x71E29371u, 0xD8AB73D8u, 0x31625331u, 0x152A3F15u,
        0x04080C04u, 0xC79552C7u, 0x23466523u, 0xC39D5EC3u, 0x18302818u, 0x9637A196u,
        0x050A0F05u, 0x9A2FB59Au, 0x070E0907u, 0x12243612u, 0x801B9B80u, 0xE2DF3DE2u,
        0xEBCD26EBu, 0x274E6927u, 0xB27FCDB2u, 0x75EA9F75u, 0x09121B09u, 0x831D9E83u,
        0x2C58742Cu, 0x1A342E1Au, 0x1B362D1Bu, 0x6EDCB26Eu, 0x5AB4EE5Au, 0xA05BFBA0u,
        0x52A4F652u, 0x3B764D3Bu, 0xD6B761D6u, 0xB37DCEB3u, 0x29527B29u, 0xE3DD3EE3u,
        0x2F5E712Fu, 0x84139784u, 0x53A6F553u, 0xD1B968D1u, 0x00000000u, 0xEDC12CEDu,
        0x20406020u, 0xFCE31FFCu, 0xB179C8B1u, 0x5BB6ED5Bu, 0x6AD4BE6Au, 0xCB8D46CBu,
        0xBE67D9BEu, 0x39724B39u, 0x4A94DE4Au, 0x4C98D44Cu, 0x58B0E858u, 0xCF854ACFu,
        0xD0BB6BD0u, 0xEFC52AEFu, 0xAA4FE5AAu, 0xFBED16FBu, 0x4386C543u, 0x4D9AD74Du,
        0x33665533u, 0x85119485u, 0x458ACF45u, 0xF9E910F9u, 0x02040602u, 0x7FFE817Fu,
        0x50A0F050u, 0x3C78443Cu, 0x9F25BA9Fu, 0xA84BE3A8u, 0x51A2F351u, 0xA35DFEA3u,
        0x4080C040u, 0x8F058A8Fu, 0x923FAD92u, 0x9D21BC9Du, 0x38704838u, 0xF5F104F5u,
        0xBC63DFBCu, 0xB677C1B6u, 0xDAAF75DAu, 0x21426321u, 0x10203010u, 0xFFE51AFFu,
        0xF3FD0EF3u, 0xD2BF6DD2u, 0xCD814CCDu, 0x0C18140Cu, 0x13263513u, 0xECC32FECu,
        0x5FBEE15Fu, 0x9735A297u, 0x4488CC44u, 0x172E3917u, 0xC49357C4u, 0xA755F2A7u,
        0x7EFC827Eu, 0x3D7A473Du, 0x64C8AC64u, 0x5DBAE75Du, 0x19322B19u, 0x73E69573u,
        0x60C0A060u, 0x81199881u, 0x4F9ED14Fu, 0xDCA37FDCu, 0x22446622u, 0x2A547E2Au,
        0x903BAB90u, 0x880B8388u, 0x468CCA46u, 0xEEC729EEu, 0xB86BD3B8u, 0x14283C14u,
        0xDEA779DEu, 0x5EBCE25Eu, 0x0B161D0Bu, 0xDBAD76DBu, 0xE0DB3BE0u, 0x32645632u,
        0x3A744E3Au, 0x0A141E0Au, 0x4992DB49u, 0x060C0A06u, 0x24486C24u, 0x5CB8E45Cu,
        0xC29F5DC2u, 0xD3BD6ED3u, 0xAC43EFACu, 0x62C4A662u, 0x9139A891u, 0x9531A495u,
        0xE4D337E4u, 0x79F28B79u, 0xE7D532E7u, 0xC88B43C8u, 0x376E5937u, 0x6DDAB76Du,
        0x8D018C8Du, 0xD5B164D5u, 0x4E9CD24Eu, 0xA949E0A9u, 0x6CD8B46Cu, 0x56ACFA56u,
        0xF4F307F4u, 0xEACF25EAu, 0x65CAAF65u, 0x7AF48E7Au, 0xAE47E9AEu, 0x08101808u,
        0xBA6FD5BAu, 0x78F08878u, 0x254A6F25u, 0x2E5C722Eu, 0x1C38241Cu, 0xA657F1A6u,
        0xB473C7B4u, 0xC69751C6u, 0xE8CB23E8u, 0xDDA17CDDu, 0x74E89C74u, 0x1F3E211Fu,
        0x4B96DD4Bu, 0xBD61DCBDu, 0x8B0D868Bu, 0x8A0F858Au, 0x70E09070u, 0x3E7C423Eu,
        0xB571C4B5u, 0x66CCAA66u, 0x4890D848u, 0x03060503u, 0xF6F701F6u, 0x0E1C120Eu,
        0x61C2A361u, 0x356A5F35u, 0x57AEF957u, 0xB969D0B9u, 0x86179186u, 0xC19958C1u,
        0x1D3A271Du, 0x9E27B99Eu, 0xE1D938E1u, 0xF8EB13F8u, 0x982BB398u, 0x11223311u,
        0x69D2BB69u, 0xD9A970D9u, 0x8E07898Eu, 0x9433A794u, 0x9B2DB69Bu, 0x1E3C221Eu,
        0x87159287u, 0xE9C920E9u, 0xCE8749CEu, 0x55AAFF55u, 0x28507828u, 0xDFA57ADFu,
        0x8C038F8Cu, 0xA159F8A1u, 0x89098089u, 0x0D1A170Du, 0xBF65DABFu, 0xE6D731E6u,
        0x4284C642u, 0x68D0B868u, 0x4182C341u, 0x9929B099u, 0x2D5A772Du, 0x0F1E110Fu,
        0xB07BCBB0u, 0x54A8FC54u, 0xBB6DD6BBu, 0x162C3A16u
    ];

    private static readonly uint[] Rijndael3 =
    [
        0xC6A56363u, 0xF8847C7Cu, 0xEE997777u, 0xF68D7B7Bu, 0xFF0DF2F2u, 0xD6BD6B6Bu,
        0xDEB16F6Fu, 0x9154C5C5u, 0x60503030u, 0x02030101u, 0xCEA96767u, 0x567D2B2Bu,
        0xE719FEFEu, 0xB562D7D7u, 0x4DE6ABABu, 0xEC9A7676u, 0x8F45CACAu, 0x1F9D8282u,
        0x8940C9C9u, 0xFA877D7Du, 0xEF15FAFAu, 0xB2EB5959u, 0x8EC94747u, 0xFB0BF0F0u,
        0x41ECADADu, 0xB367D4D4u, 0x5FFDA2A2u, 0x45EAAFAFu, 0x23BF9C9Cu, 0x53F7A4A4u,
        0xE4967272u, 0x9B5BC0C0u, 0x75C2B7B7u, 0xE11CFDFDu, 0x3DAE9393u, 0x4C6A2626u,
        0x6C5A3636u, 0x7E413F3Fu, 0xF502F7F7u, 0x834FCCCCu, 0x685C3434u, 0x51F4A5A5u,
        0xD134E5E5u, 0xF908F1F1u, 0xE2937171u, 0xAB73D8D8u, 0x62533131u, 0x2A3F1515u,
        0x080C0404u, 0x9552C7C7u, 0x46652323u, 0x9D5EC3C3u, 0x30281818u, 0x37A19696u,
        0x0A0F0505u, 0x2FB59A9Au, 0x0E090707u, 0x24361212u, 0x1B9B8080u, 0xDF3DE2E2u,
        0xCD26EBEBu, 0x4E692727u, 0x7FCDB2B2u, 0xEA9F7575u, 0x121B0909u, 0x1D9E8383u,
        0x58742C2Cu, 0x342E1A1Au, 0x362D1B1Bu, 0xDCB26E6Eu, 0xB4EE5A5Au, 0x5BFBA0A0u,
        0xA4F65252u, 0x764D3B3Bu, 0xB761D6D6u, 0x7DCEB3B3u, 0x527B2929u, 0xDD3EE3E3u,
        0x5E712F2Fu, 0x13978484u, 0xA6F55353u, 0xB968D1D1u, 0x00000000u, 0xC12CEDEDu,
        0x40602020u, 0xE31FFCFCu, 0x79C8B1B1u, 0xB6ED5B5Bu, 0xD4BE6A6Au, 0x8D46CBCBu,
        0x67D9BEBEu, 0x724B3939u, 0x94DE4A4Au, 0x98D44C4Cu, 0xB0E85858u, 0x854ACFCFu,
        0xBB6BD0D0u, 0xC52AEFEFu, 0x4FE5AAAAu, 0xED16FBFBu, 0x86C54343u, 0x9AD74D4Du,
        0x66553333u, 0x11948585u, 0x8ACF4545u, 0xE910F9F9u, 0x04060202u, 0xFE817F7Fu,
        0xA0F05050u, 0x78443C3Cu, 0x25BA9F9Fu, 0x4BE3A8A8u, 0xA2F35151u, 0x5DFEA3A3u,
        0x80C04040u, 0x058A8F8Fu, 0x3FAD9292u, 0x21BC9D9Du, 0x70483838u, 0xF104F5F5u,
        0x63DFBCBCu, 0x77C1B6B6u, 0xAF75DADAu, 0x42632121u, 0x20301010u, 0xE51AFFFFu,
        0xFD0EF3F3u, 0xBF6DD2D2u, 0x814CCDCDu, 0x18140C0Cu, 0x26351313u, 0xC32FECECu,
        0xBEE15F5Fu, 0x35A29797u, 0x88CC4444u, 0x2E391717u, 0x9357C4C4u, 0x55F2A7A7u,
        0xFC827E7Eu, 0x7A473D3Du, 0xC8AC6464u, 0xBAE75D5Du, 0x322B1919u, 0xE6957373u,
        0xC0A06060u, 0x19988181u, 0x9ED14F4Fu, 0xA37FDCDCu, 0x44662222u, 0x547E2A2Au,
        0x3BAB9090u, 0x0B838888u, 0x8CCA4646u, 0xC729EEEEu, 0x6BD3B8B8u, 0x283C1414u,
        0xA779DEDEu, 0xBCE25E5Eu, 0x161D0B0Bu, 0xAD76DBDBu, 0xDB3BE0E0u, 0x64563232u,
        0x744E3A3Au, 0x141E0A0Au, 0x92DB4949u, 0x0C0A0606u, 0x486C2424u, 0xB8E45C5Cu,
        0x9F5DC2C2u, 0xBD6ED3D3u, 0x43EFACACu, 0xC4A66262u, 0x39A89191u, 0x31A49595u,
        0xD337E4E4u, 0xF28B7979u, 0xD532E7E7u, 0x8B43C8C8u, 0x6E593737u, 0xDAB76D6Du,
        0x018C8D8Du, 0xB164D5D5u, 0x9CD24E4Eu, 0x49E0A9A9u, 0xD8B46C6Cu, 0xACFA5656u,
        0xF307F4F4u, 0xCF25EAEAu, 0xCAAF6565u, 0xF48E7A7Au, 0x47E9AEAEu, 0x10180808u,
        0x6FD5BABAu, 0xF0887878u, 0x4A6F2525u, 0x5C722E2Eu, 0x38241C1Cu, 0x57F1A6A6u,
        0x73C7B4B4u, 0x9751C6C6u, 0xCB23E8E8u, 0xA17CDDDDu, 0xE89C7474u, 0x3E211F1Fu,
        0x96DD4B4Bu, 0x61DCBDBDu, 0x0D868B8Bu, 0x0F858A8Au, 0xE0907070u, 0x7C423E3Eu,
        0x71C4B5B5u, 0xCCAA6666u, 0x90D84848u, 0x06050303u, 0xF701F6F6u, 0x1C120E0Eu,
        0xC2A36161u, 0x6A5F3535u, 0xAEF95757u, 0x69D0B9B9u, 0x17918686u, 0x9958C1C1u,
        0x3A271D1Du, 0x27B99E9Eu, 0xD938E1E1u, 0xEB13F8F8u, 0x2BB39898u, 0x22331111u,
        0xD2BB6969u, 0xA970D9D9u, 0x07898E8Eu, 0x33A79494u, 0x2DB69B9Bu, 0x3C221E1Eu,
        0x15928787u, 0xC920E9E9u, 0x8749CECEu, 0xAAFF5555u, 0x50782828u, 0xA57ADFDFu,
        0x038F8C8Cu, 0x59F8A1A1u, 0x09808989u, 0x1A170D0Du, 0x65DABFBFu, 0xD731E6E6u,
        0x84C64242u, 0xD0B86868u, 0x82C34141u, 0x29B09999u, 0x5A772D2Du, 0x1E110F0Fu,
        0x7BCBB0B0u, 0xA8FC5454u, 0x6DD6BBBBu, 0x2C3A1616u
    ];

    private static byte GetByteFrom(uint value, int position) => (byte)(value >> (position * 8));

    // Match the source expression, including signed char promotion.
    private static uint DecodeSigned32(ReadOnlySpan<byte> data)
    {
        unchecked
        {
            int b0 = (sbyte)data[0];
            int b1 = (sbyte)data[1];
            int b2 = (sbyte)data[2];
            int b3 = (sbyte)data[3];
            return (uint)(b3 | ((b2 | ((b1 | (b0 << 8)) << 8)) << 8));
        }
    }

    public void SetKey(ReadOnlySpan<byte> key)
    {
        if (key.Length < 16) throw new ArgumentException("Snow key must be at least 16 bytes.", nameof(key));
        unchecked
        {

        uint v10 = 0;

        uint v11 = 0;

        uint v12 = 0;

        uint v13 = 0;

        uint v14 = 0;

        uint v15 = 0;

        uint v16 = 0;

        uint v17 = 0;

        uint v18 = 0;

        uint v19 = 0;

        uint v20 = 0;

        uint v21 = 0;

        uint v22 = 0;

        uint v23 = 0;

        uint v24 = 0;

        uint v25 = 0;

        uint v26 = 0;

        uint v27 = 0;

        uint v28 = 0;

        uint v29 = 0;

        uint v30 = 0;

        uint v31 = 0;

        uint v32 = 0;

        uint v33 = 0;

        uint v34 = 0;

        uint v35 = 0;

        uint v36 = 0;

        uint v37 = 0;

        uint v38 = 0;

        uint v39 = 0;

        uint v40 = 0;

        uint v41 = 0;

        uint v42 = 0;

        uint v43 = 0;

        uint v44 = 0;

        uint v45 = 0;

        uint v46 = 0;

        uint v47 = 0;

        uint v48 = 0;

        uint v49 = 0;

        uint v50 = 0;

        uint v51 = 0;

        uint v52 = 0;

        uint v53 = 0;

        uint v54 = 0;

        uint v55 = 0;

        uint v56 = 0;

        uint v57 = 0;

        uint v58 = 0;

        uint v59 = 0;

        uint v60 = 0;

        uint v61 = 0;

        uint v62 = 0;

        uint v63 = 0;

        uint v64 = 0;

        uint v65 = 0;

        uint v66 = 0;

        uint v67 = 0;

        uint v68 = 0;

        uint v69 = 0;

        uint v70 = 0;

        uint v71 = 0;

        uint v72 = 0;

        uint v73 = 0;

        uint v74 = 0;

        uint v75 = 0;

        uint v76 = 0;

        uint v77 = 0;

        uint v78 = 0;

        uint v79 = 0;

        uint v80 = 0;

        uint v81 = 0;

        uint v82 = 0;

        uint v83 = 0;

        uint v84 = 0;

        uint v85 = 0;

        uint v86 = 0;

        uint v87 = 0;

        bool v88 = false;

        uint v90 = 0;

        uint v91 = 0;

        uint v92 = 0;

        uint v93 = 0;

        uint v94 = 0;

        uint v95 = 0;

        uint v96 = 0;

        uint v97 = 0;

        uint v98 = 0;

        uint v99 = 0;

        uint v100 = 0;

        uint v101 = 0;

        uint v102 = 0;

        uint v103 = 0;

        uint v104 = 0;

        uint v105 = 0;

        uint v106 = 0;

        uint v107 = 0;

        uint v108 = 0;

        uint v109 = 0;

        uint v110 = 0;


    _state[0] = DecodeSigned32(key.Slice(0, 4));
    _state[1] = DecodeSigned32(key.Slice(4, 4));
    _state[2] = DecodeSigned32(key.Slice(8, 4));
    _state[3] = DecodeSigned32(key.Slice(12, 4));
    _state[4] = ~_state[0];
    _state[5] = ~_state[1];
    _state[6] = ~_state[2];
    _state[7] = ~_state[3];

    _state[8] = _state[0];
    _state[9] = _state[1];
    _state[10] = _state[2];
    _state[11] = _state[3];
    _state[12] = _state[4];
    _state[13] = _state[5];
    _state[14] = _state[6];
    _state[15] = _state[7];

    v104 = _state[3];
    v10 = 0;
    v11 = _state[10];
    v12 = 0;
    v102 = _state[5];
    v98 = _state[6];
    v110 = _state[0];
    v109 = _state[8];
    v108 = _state[1];
    v107 = _state[9];
    v106 = _state[2];
    v99 = _state[11];
    v93 = _state[13];
    v95 = _state[13];
    v103 = _state[4];
    v100 = _state[14];
    v101 = _state[7];
    v13 = _state[15];
    v105 = _state[10];
    v94 = 0;
    v92 = 0;
    v97 = _state[12];
    v91 = 2;
    while (true)
    {
        v14 = v92 + v11;
        v96 = v12 ^ (v110 + v10) ^ v93 ^ (v13 << 8) ^ (v103 >> 8) ^
              DivA[(byte)v103] ^ MulA[v13 >> 24];
        v15 = Rijndael0[(byte)v94] ^ Rijndael3[v94 >> 24] ^
              Rijndael1[(byte)(v94 >> 8)] ^
              Rijndael2[(byte)(v94 >> 16)];

        v16 = v97 ^ (v104 >> 8) ^ (v100 << 8) ^ (v14 + v96) ^
              DivA[(byte)v104] ^ MulA[v100 >> 24];
        v100 = v15 ^ v16;
        v17 = Rijndael0[(byte)v14] ^ Rijndael3[v14 >> 24] ^
              Rijndael1[(byte)(v14 >> 8)] ^
              Rijndael2[(byte)(v14 >> 16)];

        v18 = v17 + v109;
        v95 = v17 ^ ((v15 ^ v16) + v15 + v107) ^ (v106 >> 8) ^ (v95 << 8) ^
              DivA[(byte)v106] ^
              MulA[(ulong)v95 >> 24] ^ v99;
        v19 = Rijndael0[(byte)(v15 + v107)] ^
              Rijndael3[(v15 + v107) >> 24] ^
              Rijndael1[(byte)((ushort)(v15 + v107) >> 8)] ^
              Rijndael2[(byte)((v15 + v107) >> 16)];
        v20 = (v108 >> 8) ^ (v97 << 8) ^ DivA[(byte)v108] ^
              MulA[(ulong)v97 >> 24];

        _state[18] = v19 + v101;
        v97 = v19 ^ (v18 + v95) ^ v105 ^ v20;
        v21 = v19 + v101 + v97;
        v22 = (byte)(v19 + v101);
        v23 = Rijndael0[(byte)v18] ^ Rijndael3[v18 >> 24] ^
              Rijndael1[(byte)(v18 >> 8)] ^
              Rijndael2[(byte)(v18 >> 16)];
        v24 = v23 + v98;
        v99 = v23 ^ v21 ^ v107 ^ (v99 << 8) ^ (v110 >> 8) ^
              DivA[(byte)v110] ^
              MulA[(ulong)v99 >> 24];
        v25 = Rijndael0[v22] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v26 = GetByteFrom(_state[18], 3);
        v27 = MulA[v105 >> 24];
        _state[18] = v24;
        v28 = Rijndael3[v26] ^ v25;
        v29 = v28 + v102;
        v105 = v28 ^ (v24 + v99) ^ v109 ^ (v96 >> 8) ^ (v105 << 8) ^
               DivA[(byte)v96] ^ v27;
        v30 = (byte)v24;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v28 + v102);
        v31 = v28 + v102 + v105;
        v32 = Rijndael0[v30] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v33 = GetByteFrom(_state[18], 3);
        _state[18] = v29;
        v34 = Rijndael3[v33] ^ v32;
        v35 = v34 + v103;
        v107 = v34 ^ v31 ^ v101 ^ (v107 << 8) ^ (v100 >> 8) ^
               DivA[(byte)v100] ^ MulA[v107 >> 24];
        v36 = (byte)v24;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v34 + v103);
        v37 = v34 + v103 + v107;
        v38 = Rijndael0[v36] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v39 = GetByteFrom(_state[18], 3);
        _state[18] = v35;
        v40 = Rijndael3[v39] ^ v38;
        v41 = v40 + v104;
        v109 = v40 ^ v37 ^ v98 ^ (v109 << 8) ^ (v95 >> 8) ^
               DivA[(byte)v95] ^ MulA[v109 >> 24];
        v42 = (byte)v24;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v40 + v104);
        v43 = v40 + v104 + v109;
        v44 = Rijndael0[v42] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v45 = GetByteFrom(_state[18], 3);
        _state[18] = v41;
        v46 = Rijndael3[v45] ^ v44;
        v47 = v46 + v106;
        v101 = v46 ^ v43 ^ v102 ^ (v101 << 8) ^ (v97 >> 8) ^
               DivA[(byte)v97] ^ MulA[v101 >> 24];
        v48 = (byte)v24;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v46 + v106);
        v49 = v46 + v106 + v101;
        v50 = Rijndael0[v48] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v51 = GetByteFrom(_state[18], 3);
        _state[18] = v47;
        v52 = Rijndael3[v51] ^ v50;
        v53 = v52 + v108;
        v54 = v52 ^ v49 ^ v103 ^ (v99 >> 8) ^ (v98 << 8) ^
              DivA[(byte)v99] ^ MulA[v98 >> 24];
        v98 = v54;
        v55 = (byte)v24;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v52 + v108);
        v56 = Rijndael0[v55] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v57 = GetByteFrom(_state[18], 3);
        _state[18] = v53;
        v58 = Rijndael3[v57] ^ v56;
        v59 = v58 ^ (v53 + v54) ^ v104 ^ (v105 >> 8) ^ (v102 << 8) ^
              DivA[(byte)v105] ^ MulA[v102 >> 24];
        v60 = v58 + v110;
        v102 = v59;
        v61 = (byte)v24;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v58 + v110);
        v62 = Rijndael0[v61] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v63 = GetByteFrom(_state[18], 3);
        _state[18] = v60;
        v64 = Rijndael3[v63] ^ v62;
        v65 = v64 ^ (v60 + v59) ^ v106 ^ (v107 >> 8) ^ (v103 << 8) ^
              DivA[(byte)v107] ^ MulA[v103 >> 24];
        v66 = v64 + v96;
        v103 = v65;
        v67 = (byte)v24;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v64 + v96);
        v68 = Rijndael0[v67] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v69 = GetByteFrom(_state[18], 3);
        _state[18] = v66;
        v70 = Rijndael3[v69] ^ v68;
        v104 = v70 ^ (v66 + v65) ^ v108 ^ (v109 >> 8) ^ (v104 << 8) ^
               DivA[(byte)v109] ^ MulA[v104 >> 24];
        v71 = v70 + v100;
        v72 = (byte)v24;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v70 + v100);
        v73 = v70 + v100 + v104;
        v74 = Rijndael0[v72] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v75 = MulA[v106 >> 24];
        v76 = GetByteFrom(_state[18], 3);
        _state[18] = v71;
        v77 = Rijndael3[v76] ^ v74;
        v93 = v95;
        v106 = v77 ^ v73 ^ v110 ^ (v101 >> 8) ^ (v106 << 8) ^
               DivA[(byte)v101] ^ v75;
        v78 = v77 + v95;
        v79 = MulA[v108 >> 24];
        v80 = Rijndael3[GetByteFrom(_state[18], 3)] ^
              Rijndael0[(byte)v24] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        _state[18] = v78;
        v24 = (v24 & 0xFFFFFF00u) | (byte)(v80 + v97);
        v108 = v80 ^ (v78 + v106) ^ v96 ^ (v98 >> 8) ^ (v108 << 8) ^
               DivA[(byte)v98] ^ v79;
        v81 = Rijndael0[(byte)v78] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v82 = GetByteFrom(_state[18], 3);
        _state[18] = v80 + v97;
        v83 = Rijndael3[v82] ^ v81;
        v84 = v83 ^ (v80 + v97 + v108);
        v90 = v84;
        v94 = v83 + v99;
        v85 = v84 ^ v100 ^ (v102 >> 8) ^ (v110 << 8) ^
              DivA[(byte)v102] ^ MulA[v110 >> 24];
        v10 = v83 + v99;
        v110 = v85;
        v86 = Rijndael0[(byte)v24] ^
              Rijndael2[GetByteFrom(_state[18], 2)] ^
              Rijndael1[GetByteFrom(_state[18], 1)];
        v87 = GetByteFrom(_state[18], 3);
        _state[18] = v10;
        v12 = Rijndael3[v87] ^ v86;
        v88 = v91-- == 1;
        v92 = v12;
        if (v88)
            break;
        v13 = v96;
        v11 = v105;
    }
    _state[0] = v85;
    _state[8] = v109;
    _state[1] = v108;
    _state[9] = v107;
    _state[2] = v106;
    _state[10] = v105;
    _state[3] = v104;
    _state[11] = v99;
    _state[4] = v103;
    _state[5] = v102;
    _state[6] = v98;
    _state[7] = v101;
    _state[16] = v90;
    _state[15] = v96;
    _state[13] = v95;
    _state[17] = v10;
    _state[14] = v100;
    _state[19] = v12;
    _state[12] = v97;

    _blocksAvailable = 16;
        }
    }

    private void DecryptBlock()
    {
        unchecked
        {

        uint v2 = 0;

        uint v3 = 0;

        uint v4 = 0;

        uint v5 = 0;

        uint v6 = 0;

        uint v7 = 0;

        uint v8 = 0;

        uint v9 = 0;

        uint v10 = 0;

        uint v11 = 0;

        uint v12 = 0;

        uint v13 = 0;

        uint v14 = 0;

        uint v15 = 0;

        uint v16 = 0;

        uint v17 = 0;

        uint v18 = 0;

        uint v19 = 0;

        uint v20 = 0;

        uint v21 = 0;

        uint v22 = 0;

        uint v23 = 0;

        uint v24 = 0;

        uint v25 = 0;

        uint v26 = 0;

        uint v27 = 0;

        uint v28 = 0;

        uint v29 = 0;

        uint v30 = 0;

        uint v31 = 0;

        uint v32 = 0;

        uint v33 = 0;

        uint v34 = 0;

        uint v35 = 0;

        uint v36 = 0;

        uint v37 = 0;

        uint v38 = 0;

        uint v39 = 0;

        uint v40 = 0;

        uint v41 = 0;

        uint v42 = 0;

        uint v43 = 0;

        uint v44 = 0;

        uint v45 = 0;

        uint v46 = 0;

        uint v47 = 0;

        uint v48 = 0;

        uint v49 = 0;

        uint v50 = 0;

        uint v51 = 0;

        uint v52 = 0;

        uint v53 = 0;

        uint v54 = 0;

        uint v55 = 0;

        uint v56 = 0;

        uint v57 = 0;

        uint v58 = 0;

        uint v59 = 0;

        uint v60 = 0;

        uint v61 = 0;

        uint v62 = 0;

        uint v63 = 0;

        uint v64 = 0;

        uint v65 = 0;

        uint v66 = 0;

        uint v67 = 0;

        uint v68 = 0;

        uint v69 = 0;

        uint v70 = 0;

        uint v71 = 0;

        uint v72 = 0;

        uint v73 = 0;

        uint v74 = 0;

        uint v75 = 0;

        uint v76 = 0;

        uint v77 = 0;

        uint v78 = 0;

        uint v79 = 0;

        uint v80 = 0;

        uint v81 = 0;

        uint v82 = 0;

        uint v83 = 0;

        uint v84 = 0;

        uint v85 = 0;

        uint v86 = 0;

        uint v87 = 0;

        uint v88 = 0;

        uint v89 = 0;

        uint v90 = 0;

        uint v91 = 0;

        uint v92 = 0;

    v2 = _state[15];
    v3 = _state[15];
    v4 = _state[4];
    v5 = DivA[(byte)v4] ^ MulA[v3 >> 24];
    v6 = _state[18];
    v7 = _state[13] ^ (v2 << 8) ^ (v4 >> 8) ^ v5;
    v8 = _state[19] + _state[10];
    v9 = Rijndael2[(byte)(_state[18] >> 16)];
    v10 = (byte)((ushort)_state[18] >> 8);
    _state[15] = v7;
    _state[18] = v8;
    v11 = Rijndael0[(byte)v6] ^ Rijndael3[v6 >> 24] ^
          Rijndael1[v10] ^ v9;
    _state[19] = v11;
    _buffer[0] = _state[14] ^ v11 ^ (v8 + v7);
    v12 = _state[18];
    v13 = _state[12] ^ (_state[14] << 8) ^
          (_state[3] >> 8) ^ DivA[(byte)_state[3]] ^
          MulA[_state[14] >> 24];
    v14 = _state[9] + _state[19];
    v15 = (byte)(_state[18] >> 16);
    v16 = (byte)((ushort)_state[18] >> 8);
    _state[14] = v13;
    v17 = Rijndael2[v15];
    _state[18] = v14;
    v18 = Rijndael0[(byte)v12] ^ Rijndael3[v12 >> 24] ^
          Rijndael1[v16] ^ v17;
    _state[19] = v18;
    _buffer[1] = _state[13] ^ v18 ^ (v14 + v13);
    v19 = _state[18];
    v20 = _state[11] ^ (_state[13] << 8) ^
          (_state[2] >> 8) ^ DivA[(byte)_state[2]] ^
          MulA[_state[13] >> 24];
    v21 = _state[8] + _state[19];
    v22 = Rijndael2[(byte)(_state[18] >> 16)];
    v23 = (byte)((ushort)_state[18] >> 8);
    _state[13] = v20;
    _state[18] = v21;
    v24 = Rijndael0[(byte)v19] ^ Rijndael3[v19 >> 24] ^
          Rijndael1[v23] ^ v22;
    _state[19] = v24;
    _buffer[2] = _state[12] ^ v24 ^ (v21 + v20);
    v25 = _state[10] ^ (_state[12] << 8) ^
          (_state[1] >> 8) ^ DivA[(byte)_state[1]] ^
          MulA[_state[12] >> 24];
    _state[17] = _state[7] + _state[19];
    v26 = _state[18];
    _state[12] = v25;
    v27 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael0[(byte)v26] ^ Rijndael3[v26 >> 24];
    v28 = _state[17];
    _state[18] = v28;
    _state[19] = v27;
    _buffer[3] = _state[11] ^ v27 ^ (v25 + v28);
    v29 = GetByteFrom(_state[18], 3);
    v30 = _state[9] ^ (_state[11] << 8) ^
          (_state[0] >> 8) ^ DivA[(byte)_state[0]] ^
          MulA[_state[11] >> 24];
    _state[17] = _state[6] + _state[19];
    v31 = (byte)_state[18];
    _state[11] = v30;
    v32 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v29] ^ Rijndael0[v31];
    v33 = _state[17];
    _state[18] = v33;
    v34 = v32 ^ _state[10] ^ (v30 + v33);
    _state[19] = v32;
    _buffer[4] = v34;
    v35 = GetByteFrom(_state[18], 3);
    v36 = _state[8] ^ (_state[10] << 8) ^
          (_state[15] >> 8) ^
          DivA[(byte)_state[15]] ^
          MulA[GetByteFrom(_state[10], 3)];
    _state[17] = _state[5] + _state[19];
    v37 = (byte)_state[18];
    _state[10] = v36;
    v38 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v35] ^ Rijndael0[v37];
    v39 = _state[17];
    _state[18] = v39;
    _state[19] = v38;
    _buffer[5] = _state[9] ^ v38 ^ (v36 + v39);
    v40 = GetByteFrom(_state[18], 3);
    v41 = _state[7] ^ (_state[9] << 8) ^
          (_state[14] >> 8) ^
          DivA[(byte)_state[14]] ^
          MulA[GetByteFrom(_state[9], 3)];
    _state[17] = _state[19] + _state[4];
    v42 = (byte)_state[18];
    _state[9] = v41;
    v43 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v40] ^ Rijndael0[v42];
    v44 = _state[17];
    _state[18] = v44;
    _state[19] = v43;
    _buffer[6] = _state[8] ^ v43 ^ (v41 + v44);
    v45 = (_state[8] << 8) ^ (_state[13] >> 8) ^
          DivA[(byte)_state[13]] ^
          MulA[GetByteFrom(_state[8], 3)];
    _state[17] = _state[3] + _state[19];
    v46 = (byte)_state[18];
    v47 = GetByteFrom(_state[18], 3);
    v48 = _state[6] ^ v45;
    _state[8] = v48;
    v49 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v47] ^ Rijndael0[v46];
    v50 = _state[17];
    _state[18] = v50;
    _state[19] = v49;
    _buffer[7] = _state[7] ^ v49 ^ (v48 + v50);
    v51 = GetByteFrom(_state[18], 3);
    v52 = _state[5] ^ (_state[7] << 8) ^
          (_state[12] >> 8) ^
          DivA[(byte)_state[12]] ^
          MulA[GetByteFrom(_state[7], 3)];
    _state[17] = _state[2] + _state[19];
    v53 = (byte)_state[18];
    _state[7] = v52;
    v54 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v51] ^ Rijndael0[v53];
    v55 = _state[17];
    _state[18] = v55;
    _state[19] = v54;
    _buffer[8] = _state[6] ^ v54 ^ (v52 + v55);
    v56 = GetByteFrom(_state[18], 3);
    v57 = _state[4] ^ (_state[6] << 8) ^
          (_state[11] >> 8) ^
          DivA[(byte)_state[11]] ^
          MulA[GetByteFrom(_state[6], 3)];
    _state[17] = _state[1] + _state[19];
    v58 = (byte)_state[18];
    _state[6] = v57;
    v59 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v56] ^ Rijndael0[v58];
    v60 = _state[17];
    _state[18] = v60;
    _state[19] = v59;
    _buffer[9] = _state[5] ^ v59 ^ (v57 + v60);
    v61 = (_state[5] << 8) ^ (_state[10] >> 8) ^
          DivA[(byte)_state[10]] ^
          MulA[GetByteFrom(_state[5], 3)];
    v62 = GetByteFrom(_state[18], 3);
    _state[17] = _state[0] + _state[19];
    v63 = (byte)_state[18];
    v64 = _state[3] ^ v61;
    _state[5] = v64;
    v65 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v62] ^ Rijndael0[v63];
    v66 = _state[17];
    _state[18] = v66;
    v67 = v65 ^ _state[4] ^ (v64 + v66);
    _state[19] = v65;
    _buffer[10] = v67;
    v68 = GetByteFrom(_state[18], 3);
    v69 = _state[2] ^ (_state[4] << 8) ^ (_state[9] >> 8) ^
          DivA[(byte)_state[9]] ^
          MulA[GetByteFrom(_state[4], 3)];
    _state[17] = _state[15] + _state[19];
    v70 = (byte)_state[18];
    _state[4] = v69;
    v71 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v68] ^ Rijndael0[v70];
    v72 = _state[17];
    _state[18] = v72;
    _state[19] = v71;
    _buffer[11] = _state[3] ^ v71 ^ (v69 + v72);
    v73 = GetByteFrom(_state[18], 3);
    v74 = _state[1] ^ (_state[3] << 8) ^ (_state[8] >> 8) ^
          DivA[(byte)_state[8]] ^
          MulA[GetByteFrom(_state[3], 3)];
    _state[17] = _state[14] + _state[19];
    v75 = (byte)_state[18];
    _state[3] = v74;
    v76 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v73] ^ Rijndael0[v75];
    v77 = _state[17];
    _state[18] = v77;
    _state[19] = v76;
    _buffer[12] = _state[2] ^ v76 ^ (v74 + v77);
    v78 = GetByteFrom(_state[18], 3);
    v79 = _state[0] ^ (_state[2] << 8) ^ (_state[7] >> 8) ^
          DivA[(byte)_state[7]] ^
          MulA[GetByteFrom(_state[2], 3)];
    _state[17] = _state[13] + _state[19];
    v80 = (byte)(_state[18]);
    _state[2] = v79;
    v81 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v78] ^ Rijndael0[v80];
    v82 = _state[17];
    _state[18] = v82;
    _state[19] = v81;
    _buffer[13] = _state[1] ^ v81 ^ (v79 + v82);
    v83 = GetByteFrom(_state[18], 3);
    v84 = _state[15] ^ (_state[1] << 8) ^
          (_state[6] >> 8) ^ DivA[(byte)_state[6]] ^
          MulA[GetByteFrom(_state[1], 3)];
    _state[17] = _state[12] + _state[19];
    v85 = (byte)(_state[18]);
    _state[1] = v84;
    v86 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v83] ^ Rijndael0[v85];
    v87 = _state[17];
    _state[18] = v87;
    _state[19] = v86;
    _buffer[14] = _state[0] ^ v86 ^ (v84 + v87);
    v88 = _state[19];
    v89 = _state[14] ^ (_state[5] >> 8) ^
          (_state[0] << 8) ^ DivA[(byte)_state[5]] ^
          MulA[GetByteFrom(_state[0], 3)];
    _state[0] = v89;
    v90 = GetByteFrom(_state[18], 3);
    _state[17] = _state[11] + v88;
    v91 = Rijndael2[GetByteFrom(_state[18], 2)] ^
          Rijndael1[GetByteFrom(_state[18], 1)] ^
          Rijndael3[v90] ^ Rijndael0[(byte)_state[18]];
    v92 = _state[17];
    _state[18] = v92;
    _state[19] = v91;
    _buffer[15] = _state[15] ^ v91 ^ (v89 + v92);
        }
    }

    public void Decrypt(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if ((input.Length & 3) != 0 || output.Length < input.Length)
            throw new ArgumentException("Snow input must be a multiple of four bytes.");
        for (int offset = 0; offset < input.Length; offset += 4)
        {
            if (_blocksAvailable == 16)
            {
                DecryptBlock();
                _blocksAvailable = 0;
            }
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(offset, 4));
            uint result = unchecked(value - _buffer[_blocksAvailable++]);
            BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(offset, 4), result);
        }
    }
}
