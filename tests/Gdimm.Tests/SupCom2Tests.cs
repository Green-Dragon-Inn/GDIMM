using System.Security.Cryptography;
using System.Text;
using Gdimm.Plugins;
using SupCom2Support;
using Xunit;

namespace Gdimm.Tests;

/// <summary>The Supreme Commander 2 plugin's .enc stamp, against stamps the old SupCom 2 Mod Manager (sc2mm.py) made.</summary>
public class SupCom2Tests
{
    // (an archive's MD5, the IV as hex, the stamp sc2mm.py's enc_text_for_md5 gives for them)
    static readonly (string Md5, string Iv, string Stamp)[] FromTheOldManager =
    [
        ("b44bea96c825c51ba232b60cf27bcb73", "913dde0772341a50", "kT3eB3I0GlCjNNRSkS3rv9szETppaTsD4byoeLAoqkg="),
        ("aad8d268b95fe1796a447b5c8012d47c", "2aab2115affea9de", "KqshFa/+qd7GUQs9WxICZs0RS/EXqV6FnLMxTC6FS2E="),
        ("d362823ffec7e96fa90492b343c8313d", "bf83e8f77b82b7cc", "v4Po93uCt8yOc4lTO1e6Zmtdf6zqAFdq6aaDo8EKQ48="),
        ("100efbee66f8c8891ffaebb7de16b097", "d509c7a82da84f21", "1QnHqC2oTyEOHSFoHJGGIfqcTWV/L3Mumarqc1KEnQA="),
        ("0f0fcd61c2797a2ec536186d974f6415", "eb87b7fef8c1253f", "64e3/vjBJT/8X4WwJ1qdq9reQxBGd4xeBjFNm2OB5Ok="),
        ("051b97f5c93e7fd00db6ee35216753f5", "f180331789b3e36c", "8YAzF4mz42zz5qW+pHXN6MGWbkCEQ+SHGNY8s2IJpgY="),
        ("a88602cfcae0e9d76fc994cc76b8575a", "bfad83ab14e4a895", "v62DqxTkqJWL7UGN2OQkehCHnkvlQH3VuIgNqB1inlA="),
        ("d5d9861108fd32cd283ebd2656cb87d4", "884bc039b70bbd7d", "iEvAObcLvX3xitnLHdhTpXN5wFefRLo/RZ10oScwxeo="),
        ("2aceca32e18714272fa86e75abbe0d69", "ac9d6b9d94c7bd86", "rJ1rnZTHvYb1np9968D9TS9Dp2YiYnD9YU3s9+kBVpc="),
        ("320ac78d38fcd744266bfdc43b8d8673", "a3429a43dde35845", "o0KaQ93jWEVc71QotCDi3RhvVF6dK95T4Rcn5LTsJ5A="),
        ("43fe1dded7541084382de372725211ee", "56e82ab79f157812", "Vugqt58VeBIg60iji7BohFEpXErNpnVwLKIdaZn+Afs="),
        ("ccba5fc08d4f9546d302d36eb4042d00", "c41d6e1d23bb0f12", "xB1uHSO7DxKZp/7zA/22FHEJz/uUmwWW5q6Y58HIhy4="),
        ("c6d6b2bf2bb1e8ed97e4c75405d7a623", "ac7f67efd8718ac6", "rH9n79hxisZhXWbCYPLBmi69XgpkGQvbCGk4i98ZKRA="),
        ("db17811cf5bacab6a341bb6550040279", "284c9f98960fb7b0", "KEyfmJYPt7Cp/csJa+cjVimKZ1T2Hi6sNMt9iBaQZaI="),
        ("a961214c9ad1b89f5e4c621fc56419e0", "7cb2f858575e8109", "fLL4WFdegQma6ANGy5MsKdXje0fls9lpT5vJe3nH2Ug="),
        ("74b62b13c718344f51fca4cf2045a72d", "db4dbacddcaa8540", "2026zdyqhUBciqg3tvgXnDMO8hJsEhrjzqaEwpJm/sg="),
        ("811ece21e25a0c10e429c29f34f31a7c", "e16a10a873180877", "4WoQqHMYCHcPCq8uTQmaQu7EFWIP3o2bWYmSQVnJn64="),
        ("930561b1e2f7f1e3265dc51d7d06e9ec", "942b427617e95587", "lCtCdhfpVYcXiVK6zxuDlycmlrDqhyjNXpMERkA9Bb4="),
        ("c4cc67e7eaacf34f3b2a41c093b76ab3", "af197d271d5dd416", "rxl9Jx1d1BZf0gaj0M2Jp71bxDDcayY+HqyFlveFFBY="),
        ("eaddbefeb52bf5668d7793d3ead380bc", "4414ab381fb047b2", "RBSrOB+wR7KmpNtCttgrMSbZHyUnIdTUa2AY5w8Ye/Y="),
        ("81cd2f668ec39c3b9f630fa88a8a9996", "841b980c4ef989ca", "hBuYDE75icoy+2fvhMBfMiRyeOYNKEnhJ6OB3lIhGoA="),
        ("47f42b40e8a688c0f07daae8dfed6570", "753620f3e164817e", "dTYg8+FkgX74lSBwQZBZ3tmWMSx5hK4/xjq136q3Pnk="),
        ("d388280ac9832157af0c045fba5e7f4b", "63934b5bf3189432", "Y5NLW/MYlDKIg1go5D6OcysgXK1mbTYwo3tgSeecss4="),
        ("8fd68617d71ba5cdfe46e949c7d61c3d", "36a9323697791c56", "NqkyNpd5HFYw6S1XmOcOkxY2CUnP4vNZ2jXMksz2DOk="),
    ];

    [Fact]
    public void The_stamp_is_the_one_the_old_manager_writes()
    {
        foreach (var (md5, iv, stamp) in FromTheOldManager)
            Assert.Equal(stamp, EncStamp.StampText(md5, Convert.FromHexString(iv)));
    }

    [Fact]
    public void A_new_stamp_keeps_the_originals_start_fits_its_archive_and_no_other()
    {
        var original = Encoding.ASCII.GetBytes(FromTheOldManager[0].Stamp);
        var archive = Encoding.ASCII.GetBytes("a modded archive");
        IFileMaker plugin = new Plugin();
        Assert.Equal(["enc"], plugin.Makes);
        var made = plugin.Make("enc", original, archive);
        Assert.Equal(44, made.Length);
        Assert.Equal(Convert.FromBase64String(Encoding.ASCII.GetString(original))[..8], Convert.FromBase64String(Encoding.ASCII.GetString(made))[..8]);
        Assert.Equal(EncStamp.StampText(Convert.ToHexString(MD5.HashData(archive)), Convert.FromHexString(FromTheOldManager[0].Iv)), Encoding.ASCII.GetString(made));
        Assert.True(EncStamp.Fits(made, archive));
        Assert.False(EncStamp.Fits(made, Encoding.ASCII.GetBytes("another archive")));
        Assert.False(EncStamp.Fits(original, archive));
        Assert.False(EncStamp.Fits(null, archive));
        Assert.Throws<InvalidOperationException>(() => plugin.Make("enc", null, archive));
    }
}
