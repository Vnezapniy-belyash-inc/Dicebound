#if UNITY_EDITOR_WIN
using System;
using System.Reflection;
using System.Security.Cryptography;
using NUnit.Framework;

public class DiceboundLssIdentityTests
{
    private static object Call(string method, params object[] args) =>
        Type.GetType("LssPlayerIdentity, Assembly-CSharp", true)
            .GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);

    [TestCase(false)]
    [TestCase(true)]
    public void FreshAndLegacyProfilesPassHostVerificationAndSurviveReload(bool legacy)
    {
        string saved = "";
        if (legacy)
        {
            using var old = new RSACryptoServiceProvider(1024) { PersistKeyInCsp = false };
            saved = (string)Call("EncodeProfile", old.ExportParameters(true));
        }
        int writes = 0;
        Action<string> save = value => { saved = value; writes++; };
        string original = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var rsa = (RSA)Call("OpenProfile", saved, save);
            string challenge = (string)Call("CreateChallenge");
            var message = (byte[])Call("ProofMessage", challenge);
            string signature = Convert.ToBase64String(rsa.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            string key = Convert.ToBase64String(rsa.ExportParameters(false).Modulus);
            string profile = (string)Call("Verify", challenge, key, signature);
            Assert.IsNotEmpty(profile);
            if (attempt == 0) original = profile;
            else Assert.AreEqual(original, profile);
            Assert.AreEqual(1, writes);
        }
    }
}
#endif
