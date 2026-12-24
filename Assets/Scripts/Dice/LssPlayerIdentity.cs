using System;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

internal static class LssPlayerIdentity
{
    private const string ProfileKey = "Lss.PlayerIdentity.v1";
    private const string Domain = "Dicebound LSS player identity v1:";
    private static RSA _key;

    internal static string CreateChallenge()
    {
        var nonce = new byte[32];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(nonce);
        return Convert.ToBase64String(nonce);
    }

    internal static bool TrySign(string challenge, out string publicKey, out string signature)
    {
        publicKey = signature = null;
        if (challenge.Length != 44) return false;
        try
        {
            _key ??= OpenProfile(PlayerPrefs.GetString(ProfileKey), SaveProfile);
            var key = _key.ExportParameters(false);
            if (key.Modulus.Length != 256 || !IsStandardExponent(key.Exponent)) return false;
            publicKey = Convert.ToBase64String(key.Modulus);
            signature = Convert.ToBase64String(_key.SignData(ProofMessage(challenge),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            return true;
        }
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        catch (LssException) { return false; }
#endif
        catch (Exception error) when (error is CryptographicException || error is NotSupportedException || error is JsonException || error is FormatException || error is PlayerPrefsException)
        {
            return false;
        }
    }

    internal static string Verify(string challenge, string publicKey, string signature)
    {
        if (publicKey.Length != 344 || signature.Length != 344) return null;
        try
        {
            var modulus = Convert.FromBase64String(publicKey);
            var proof = Convert.FromBase64String(signature);
            if (modulus.Length != 256 || modulus[0] < 0x80 || proof.Length != 256) return null;
            using var rsa = RSA.Create();
            rsa.ImportParameters(new RSAParameters { Modulus = modulus, Exponent = new byte[] { 1, 0, 1 } });
            if (!rsa.VerifyData(ProofMessage(challenge), proof, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                return null;
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(modulus));
        }
        catch (Exception error) when (error is FormatException || error is CryptographicException || error is NotSupportedException)
        {
            return null;
        }
    }

    private static RSA OpenProfile(string saved, Action<string> save)
    {
        bool create = string.IsNullOrEmpty(saved);
        RSAParameters parameters = default;
        if (!create)
        {
            parameters = LoadProfile(saved);
            // Unity Mono used the default 1024-bit key despite setting KeySize.
            // These profiles could never pass Verify. Keep all valid identities.
            create = parameters.Modulus?.Length == 128 && IsStandardExponent(parameters.Exponent);
        }

        RSA rsa = create
            ? new RSACryptoServiceProvider(2048) { PersistKeyInCsp = false }
            : RSA.Create();
        try
        {
            if (!create) rsa.ImportParameters(parameters);
            var key = rsa.ExportParameters(false);
            if (key.Modulus.Length != 256 || !IsStandardExponent(key.Exponent))
                throw new CryptographicException();
            if (create) save(EncodeProfile(rsa.ExportParameters(true)));
            return rsa;
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    private static void SaveProfile(string encoded)
    {
        PlayerPrefs.SetString(ProfileKey, encoded);
        PlayerPrefs.Save();
    }

    private static string EncodeProfile(RSAParameters key)
    {
        string json = JsonConvert.SerializeObject(Export(key));
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        var clear = Encoding.UTF8.GetBytes(json);
        try { json = "dpapi:" + Convert.ToBase64String(LssCredentialStore.Transform(clear, protect: true)); }
        finally { Array.Clear(clear, 0, clear.Length); }
#endif
        return json;
    }

    private static RSAParameters LoadProfile(string saved)
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (saved.StartsWith("dpapi:", StringComparison.Ordinal))
        {
            var clear = LssCredentialStore.Transform(Convert.FromBase64String(saved.Substring(6)), protect: false);
            try { return Import(JsonConvert.DeserializeObject<byte[][]>(Encoding.UTF8.GetString(clear))); }
            finally { Array.Clear(clear, 0, clear.Length); }
        }
#endif
        return Import(JsonConvert.DeserializeObject<byte[][]>(saved));
    }

    private static byte[][] Export(RSAParameters key) => new[]
    {
        key.Modulus, key.Exponent, key.D, key.P, key.Q, key.DP, key.DQ, key.InverseQ
    };

    private static RSAParameters Import(byte[][] key)
    {
        if (key == null || key.Length != 8) throw new CryptographicException();
        return new RSAParameters
        {
            Modulus = key[0], Exponent = key[1], D = key[2], P = key[3], Q = key[4],
            DP = key[5], DQ = key[6], InverseQ = key[7]
        };
    }

    private static bool IsStandardExponent(byte[] value) =>
        value?.Length == 3 && value[0] == 1 && value[1] == 0 && value[2] == 1;

    private static byte[] ProofMessage(string challenge) => Encoding.ASCII.GetBytes(Domain + challenge);
}
