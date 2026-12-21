using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace KeeMan.Infrastructure
{
	/// <summary>
	/// Verifies the GitHub artifact attestation of the plugin index'
	/// plugins.json: the file must have been built and signed by the index'
	/// update workflow on its main branch. Checks the Sigstore bundle like
	/// "gh attestation verify --signer-workflow ...": the statement names the
	/// file's SHA-256, its DSSE signature was made with a Fulcio certificate
	/// for that workflow, and the Rekor transparency log recorded the
	/// signature while the certificate was valid. The Sigstore keys are
	/// pinned from its trusted_root.json.
	/// </summary>
	internal static class Attestation
	{
		internal const string Repository = "CennoxX/KeePass-Plugin-Index";
		internal const string SignerIdentity = "https://github.com/" + Repository +
			"/.github/workflows/updatePlugins.yaml@refs/heads/main";
		private const string OidcIssuer = "https://token.actions.githubusercontent.com";

		// Sigstore public-good instance (trusted_root.json of sigstore/root-signing)
		private const string FulcioIntermediate =
			"MIICGjCCAaGgAwIBAgIUALnViVfnU0brJasmRkHrn/UnfaQwCgYIKoZIzj0EAwMwKjEVMBMGA1UEChMMc2lnc3RvcmUuZGV2MREwDwYDVQQDEwhzaWdzdG9yZTAeFw0yMjA0MTMyMDA2MTVaFw0zMTEwMDUxMzU2NThaMDcxFTATBgNVBAoTDHNpZ3N0b3JlLmRldjEeMBwGA1UEAxMVc2lnc3RvcmUtaW50ZXJtZWRpYXRlMHYwEAYHKoZIzj0CAQYFK4EEACIDYgAE8RVS/ysH+NOvuDZyPIZtilgUF9NlarYpAd9HP1vBBH1U5CV77LSS7s0ZiH4nE7Hv7ptS6LvvR/STk798LVgMzLlJ4HeIfF3tHSaexLcYpSASr1kS0N/RgBJz/9jWCiXno3sweTAOBgNVHQ8BAf8EBAMCAQYwEwYDVR0lBAwwCgYIKwYBBQUHAwMwEgYDVR0TAQH/BAgwBgEB/wIBADAdBgNVHQ4EFgQU39Ppz1YkEZb5qNjpKFWixi4YZD8wHwYDVR0jBBgwFoAUWMAeX5FFpWapesyQoZMi0CrFxfowCgYIKoZIzj0EAwMDZwAwZAIwPCsQK4DYiZYDPIaDi5HFKnfxXx6ASSVmERfsynYBiX2X6SJRnZU84/9DZdnFvvxmAjBOt6QpBlc4J/0DxvkTCqpclvziL6BCCPnjdlIB3Pu3BxsPmygUY7Ii2zbdCdliiow=";
		private const string FulcioRoot =
			"MIIB9zCCAXygAwIBAgIUALZNAPFdxHPwjeDloDwyYChAO/4wCgYIKoZIzj0EAwMwKjEVMBMGA1UEChMMc2lnc3RvcmUuZGV2MREwDwYDVQQDEwhzaWdzdG9yZTAeFw0yMTEwMDcxMzU2NTlaFw0zMTEwMDUxMzU2NThaMCoxFTATBgNVBAoTDHNpZ3N0b3JlLmRldjERMA8GA1UEAxMIc2lnc3RvcmUwdjAQBgcqhkjOPQIBBgUrgQQAIgNiAAT7XeFT4rb3PQGwS4IajtLk3/OlnpgangaBclYpsYBr5i+4ynB07ceb3LP0OIOZdxexX69c5iVuyJRQ+Hz05yi+UF3uBWAlHpiS5sh0+H2GHE7SXrk1EC5m1Tr19L9gg92jYzBhMA4GA1UdDwEB/wQEAwIBBjAPBgNVHRMBAf8EBTADAQH/MB0GA1UdDgQWBBRYwB5fkUWlZql6zJChkyLQKsXF+jAfBgNVHSMEGDAWgBRYwB5fkUWlZql6zJChkyLQKsXF+jAKBggqhkjOPQQDAwNpADBmAjEAj1nHeXZp+13NWBNa+EDsDP8G1WWg1tCMWP/WHPqpaVo0jhsweNFZgSs0eE7wYI4qAjEA2WB9ot98sIkoF3vZYdd3/VtWB5b9TNMea7Ix/stJ5TfcLLeABLE4BNJOsQ4vnBHJ";
		private const string RekorKey = // SubjectPublicKeyInfo, ECDSA P-256
			"MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE2G2Y+2tabdTV5BcGiBIx0a9fAFwrkBbmLSGtks4L3qX6yYY0zufBnhC8Ur/iy55GhWP/9A/bY2LhC30M9+RYtw==";

		// SubjectPublicKeyInfo prefix of an uncompressed ECDSA P-256 key
		private static readonly byte[] g_pbP256SpkiPrefix = Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE");
		private static readonly byte[] g_pbP256Oid = { 0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07 };

		/// <summary>
		/// Looks up the attestations of the given plugins.json bytes on GitHub
		/// and accepts the file if one of them verifies. Throws an
		/// <see cref="AttestationException"/> if none does, a WebException if
		/// GitHub could not be asked. Returns GitHub's answer, with which
		/// <see cref="VerifyCatalog(byte[], string)"/> can check the file
		/// again without network access.
		/// </summary>
		public static string VerifyCatalog(byte[] pbFile)
		{
			string strHash = Integrity.Sha256Hex(pbFile).ToLowerInvariant();
			string strApi = "https://api.github.com/repos/" + Repository + "/attestations/sha256:" + strHash;
			string json;
			try { json = Net.DecodeText(Net.DownloadSecure(strApi, "application/vnd.github+json").Data); }
			catch (WebException ex)
			{
				HttpWebResponse resp = ex.Response as HttpWebResponse;
				if ((resp != null) && (resp.StatusCode == HttpStatusCode.NotFound))
					throw new AttestationException("No attestation for SHA-256 " + strHash + ".");
				throw;
			}
			VerifyCatalog(pbFile, json);
			return json;
		}

		/// <summary>
		/// Accepts the plugins.json bytes if one of the given attestations
		/// (GitHub's answer as JSON) verifies for them; throws otherwise.
		/// </summary>
		public static void VerifyCatalog(byte[] pbFile, string json)
		{
			string strHash = Integrity.Sha256Hex(pbFile).ToLowerInvariant();
			Dictionary<string, object> d = Json.Parse(json) as Dictionary<string, object>;
			List<object> l = ((d != null) ? (Get(d, "attestations") as List<object>) : null);
			if ((l == null) || (l.Count == 0))
				throw new AttestationException("No attestation for SHA-256 " + strHash + ".");

			string strError = null;
			foreach (object o in l)
			{
				// The bundle is only checked inline; bundle_url points to a
				// compressed copy of the same bundle.
				Dictionary<string, object> b = Get(o as Dictionary<string, object>, "bundle") as Dictionary<string, object>;
				if (b == null) { strError = "Attestation without bundle."; continue; }
				try { VerifyBundle(b, strHash); return; }
				catch (Exception ex) { strError = ex.Message; }
			}
			throw new AttestationException(strError);
		}

		/// <summary>Verifies a Sigstore bundle (v0.3, DSSE, Rekor v1 entry)
		/// for a file with the given SHA-256 (lower-case hex); throws if any
		/// check fails.</summary>
		internal static void VerifyBundle(Dictionary<string, object> b, string strHash)
		{
			if (Json.GetString(b, "mediaType") != "application/vnd.dev.sigstore.bundle.v0.3+json")
				Fail("Unknown bundle type.");
			Dictionary<string, object> vm = Get(b, "verificationMaterial") as Dictionary<string, object>;
			Dictionary<string, object> env = Get(b, "dsseEnvelope") as Dictionary<string, object>;
			if ((vm == null) || (env == null)) Fail("Bundle without DSSE envelope.");

			// 1) Certificate (the leaf only)
			string strCert = Json.GetString(Get(vm, "certificate") as Dictionary<string, object>, "rawBytes");
			if (strCert == null) Fail("Bundle without certificate.");
			byte[] pbCert = Convert.FromBase64String(strCert);
			using (X509Certificate2 cert = new X509Certificate2(pbCert))
			{
				CheckIdentity(cert);

				// 2) DSSE signature over the in-toto statement
				if (Json.GetString(env, "payloadType") != "application/vnd.in-toto+json") Fail("Unknown payload type.");
				string strPayload = Json.GetString(env, "payload");
				List<object> lSigs = Get(env, "signatures") as List<object>;
				if ((strPayload == null) || (lSigs == null) || (lSigs.Count != 1)) Fail("Invalid DSSE envelope.");
				string strSig = Json.GetString(lSigs[0] as Dictionary<string, object>, "sig");
				if (strSig == null) Fail("Invalid DSSE envelope.");
				byte[] pbPayload = Convert.FromBase64String(strPayload);
				byte[] pbSig = Convert.FromBase64String(strSig);
				if (!VerifyP256(CertKey(cert), Pae("application/vnd.in-toto+json", pbPayload), pbSig))
					Fail("Invalid DSSE signature.");
				CheckStatement(pbPayload, strHash);

				// 3) Transparency log: recorded while the certificate was valid
				List<object> lTlog = Get(vm, "tlogEntries") as List<object>;
				if ((lTlog == null) || (lTlog.Count == 0)) Fail("Bundle without transparency log entry.");
				string strTlogError = null;
				foreach (object o in lTlog)
				{
					try
					{
						DateTime dtSigned = CheckTlogEntry(o as Dictionary<string, object>, pbPayload, strSig, pbCert);
						CheckChain(cert, dtSigned);
						return;
					}
					catch (Exception ex) { strTlogError = ex.Message; }
				}
				Fail(strTlogError);
			}
		}

		private static void Fail(string strMessage)
		{
			throw new AttestationException(strMessage);
		}

		private static object Get(Dictionary<string, object> d, string strKey)
		{
			object o;
			return (((d != null) && d.TryGetValue(strKey, out o)) ? o : null);
		}

		/// <summary>DSSE pre-authentication encoding (the signed bytes).</summary>
		internal static byte[] Pae(string strType, byte[] pbPayload)
		{
			byte[] pbType = Encoding.UTF8.GetBytes(strType);
			byte[] pbHead = Encoding.ASCII.GetBytes("DSSEv1 " + pbType.Length + " ");
			byte[] pbMid = Encoding.ASCII.GetBytes(" " + pbPayload.Length + " ");
			return pbHead.Concat(pbType).Concat(pbMid).Concat(pbPayload).ToArray();
		}

		/// <summary>The statement must be SLSA provenance for a file with this hash.</summary>
		private static void CheckStatement(byte[] pbPayload, string strHash)
		{
			Dictionary<string, object> st = Json.Parse(Encoding.UTF8.GetString(pbPayload)) as Dictionary<string, object>;
			if ((st == null) || (Json.GetString(st, "_type") != "https://in-toto.io/Statement/v1") ||
				(Json.GetString(st, "predicateType") != "https://slsa.dev/provenance/v1"))
				Fail("Unknown attestation statement.");
			List<object> lSubjects = Get(st, "subject") as List<object>;
			if (lSubjects != null)
			{
				foreach (object o in lSubjects)
				{
					Dictionary<string, object> dg = Get(o as Dictionary<string, object>, "digest") as Dictionary<string, object>;
					if (string.Equals(Json.GetString(dg, "sha256"), strHash, StringComparison.OrdinalIgnoreCase)) return;
				}
			}
			Fail("The attestation is for a different file.");
		}

		/// <summary>The certificate must have been issued for the index' update
		/// workflow on main, with a GitHub Actions token.</summary>
		private static void CheckIdentity(X509Certificate2 cert)
		{
			List<string> lUris = null;
			string strIssuer = null;
			foreach (X509Extension ext in cert.Extensions)
			{
				string oid = ext.Oid.Value;
				if (oid == "2.5.29.17") lUris = SanUris(ext.RawData);
				else if (oid == "1.3.6.1.4.1.57264.1.8") strIssuer = DerString(ext.RawData); // OIDC issuer
			}
			if ((lUris == null) || (lUris.Count != 1) || (lUris[0] != SignerIdentity))
				Fail("The attestation was not signed by " + SignerIdentity + ".");
			if (strIssuer != OidcIssuer)
				Fail("The attestation was not signed by GitHub Actions.");
		}

		/// <summary>The certificate must chain to the pinned Fulcio root and
		/// be valid for code signing at the time it was used.</summary>
		private static void CheckChain(X509Certificate2 cert, DateTime dtSignedUtc)
		{
			if ((dtSignedUtc < cert.NotBefore.ToUniversalTime()) || (dtSignedUtc > cert.NotAfter.ToUniversalTime()))
				Fail("The signature was logged outside the certificate's validity.");

			byte[] pbInter = Convert.FromBase64String(FulcioIntermediate);
			byte[] pbRoot = Convert.FromBase64String(FulcioRoot);
			using (X509Chain chain = new X509Chain())
			{
				chain.ChainPolicy.ExtraStore.Add(new X509Certificate2(pbInter));
				chain.ChainPolicy.ExtraStore.Add(new X509Certificate2(pbRoot));
				chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
				chain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
				chain.ChainPolicy.VerificationTime = dtSignedUtc.ToLocalTime();
				chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.3")); // code signing
				chain.Build(cert);

				// The root is not in the Windows store (UntrustedRoot); any
				// other problem fails, and the chain must be exactly the pinned one
				foreach (X509ChainStatus s in chain.ChainStatus.Where(x =>
					(x.Status != X509ChainStatusFlags.NoError) && (x.Status != X509ChainStatusFlags.UntrustedRoot)))
					Fail("Invalid signing certificate: " + s.StatusInformation.Trim());
				X509ChainElementCollection els = chain.ChainElements;
				if ((els.Count != 3) || !els[1].Certificate.RawData.SequenceEqual(pbInter) ||
					!els[2].Certificate.RawData.SequenceEqual(pbRoot))
					Fail("The signing certificate was not issued by Sigstore.");
			}
		}

		/// <summary>
		/// Checks a Rekor (v1) entry: signed by the pinned log key (signed entry
		/// timestamp) and recording exactly this signature, payload and
		/// certificate. Returns when it was logged (UTC).
		/// </summary>
		private static DateTime CheckTlogEntry(Dictionary<string, object> e, byte[] pbPayload, string strSig, byte[] pbCert)
		{
			if (e == null) Fail("Invalid transparency log entry.");
			byte[] pbLogKey = Convert.FromBase64String(RekorKey);
			byte[] pbLogId = Integrity.Sha256Bytes(pbLogKey);
			string strLogId = Json.GetString(Get(e, "logId") as Dictionary<string, object>, "keyId");
			if ((strLogId == null) || !Convert.FromBase64String(strLogId).SequenceEqual(pbLogId))
				Fail("Unknown transparency log.");

			string strBody = Json.GetString(e, "canonicalizedBody");
			string strSet = Json.GetString(Get(e, "inclusionPromise") as Dictionary<string, object>, "signedEntryTimestamp");
			long lTime = 0, lIndex = 0;
			if ((strBody == null) || (strSet == null) ||
				!long.TryParse(Json.GetString(e, "integratedTime"), out lTime) ||
				!long.TryParse(Json.GetString(e, "logIndex"), out lIndex))
				Fail("Invalid transparency log entry.");

			// Signed entry timestamp: Rekor's signature over the canonical JSON
			// of body, time, log id and index (keys sorted, no spaces)
			string strSigned = "{\"body\":\"" + strBody + "\",\"integratedTime\":" + lTime +
				",\"logID\":\"" + Integrity.Sha256Hex(pbLogKey).ToLowerInvariant() + "\",\"logIndex\":" +
				lIndex + "}";
			if (!VerifyP256(SpkiKey(pbLogKey), Encoding.UTF8.GetBytes(strSigned), Convert.FromBase64String(strSet)))
				Fail("Invalid transparency log signature.");

			// The entry must be about this envelope
			Dictionary<string, object> body = Json.Parse(Encoding.UTF8.GetString(
				Convert.FromBase64String(strBody))) as Dictionary<string, object>;
			Dictionary<string, object> spec = Get(body, "spec") as Dictionary<string, object>;
			if ((Json.GetString(body, "kind") != "dsse") || (spec == null)) Fail("Unknown transparency log entry.");
			string strPayloadHash = Json.GetString(Get(spec, "payloadHash") as Dictionary<string, object>, "value");
			if (!string.Equals(strPayloadHash, Integrity.Sha256Hex(pbPayload), StringComparison.OrdinalIgnoreCase))
				Fail("The transparency log entry is for a different statement.");
			List<object> lSigs = Get(spec, "signatures") as List<object>;
			bool bSig = ((lSigs != null) && lSigs.OfType<Dictionary<string, object>>()
				.Where(s => Json.GetString(s, "signature") == strSig)
				.Select(s => Json.GetString(s, "verifier"))
				.Any(v => (v != null) && PemToDer(Encoding.ASCII.GetString(
					Convert.FromBase64String(v))).SequenceEqual(pbCert)));
			if (!bSig) Fail("The transparency log entry is for a different signature.");

			return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(lTime);
		}

		// ---- ECDSA P-256 ----

		/// <summary>Public key (X and Y, 64 bytes) of a P-256 certificate.</summary>
		private static byte[] CertKey(X509Certificate2 cert)
		{
			PublicKey pk = cert.PublicKey;
			byte[] pbKey = pk.EncodedKeyValue.RawData;
			if ((pk.Oid.Value != "1.2.840.10045.2.1") || !pk.EncodedParameters.RawData.SequenceEqual(g_pbP256Oid) ||
				(pbKey.Length != 65) || (pbKey[0] != 0x04))
				Fail("Unsupported signing key.");
			return pbKey.Skip(1).ToArray();
		}

		/// <summary>Public key (X and Y, 64 bytes) of a P-256 SubjectPublicKeyInfo.</summary>
		private static byte[] SpkiKey(byte[] pbSpki)
		{
			int n = g_pbP256SpkiPrefix.Length;
			if ((pbSpki.Length != n + 64) || !pbSpki.Take(n).SequenceEqual(g_pbP256SpkiPrefix))
				Fail("Unsupported log key.");
			return pbSpki.Skip(n).ToArray();
		}

		/// <summary>Verifies a DER-encoded ECDSA P-256/SHA-256 signature.</summary>
		internal static bool VerifyP256(byte[] pbXY, byte[] pbData, byte[] pbDerSig)
		{
			byte[] pbSig = DerSigToP1363(pbDerSig);
			if (pbSig == null) return false;
			// BCRYPT_ECCKEY_BLOB: "ECS1" (P-256 public key), key length, X, Y
			byte[] pbBlob = new byte[8 + 64];
			BitConverter.GetBytes(0x31534345).CopyTo(pbBlob, 0);
			BitConverter.GetBytes(32).CopyTo(pbBlob, 4);
			Array.Copy(pbXY, 0, pbBlob, 8, 64);
			using (CngKey k = CngKey.Import(pbBlob, CngKeyBlobFormat.EccPublicBlob))
			using (ECDsaCng ec = new ECDsaCng(k))
			{
				ec.HashAlgorithm = CngAlgorithm.Sha256;
				return ec.VerifyData(pbData, pbSig);
			}
		}

		/// <summary>DER SEQUENCE { INTEGER r, INTEGER s } to r||s (32 bytes
		/// each), as CNG expects it; null if malformed.</summary>
		internal static byte[] DerSigToP1363(byte[] pb)
		{
			try
			{
				int i = 0;
				int nSeq = ReadTlv(pb, ref i, 0x30);
				if (i + nSeq != pb.Length) return null;
				byte[] r = new byte[64];
				for (int k = 0; k < 2; ++k)
				{
					int n = ReadTlv(pb, ref i, 0x02);
					int iEnd = i + n;
					while ((n > 0) && (pb[i] == 0)) { ++i; --n; }
					if (n > 32) return null;
					Array.Copy(pb, i, r, (k * 32) + (32 - n), n);
					i = iEnd;
				}
				return ((i == pb.Length) ? r : null);
			}
			catch (Exception) { return null; }
		}

		// ---- minimal DER ----

		/// <summary>Reads a tag (must be nTag) and length at i; i then points to
		/// the content. Returns the content length.</summary>
		private static int ReadTlv(byte[] pb, ref int i, int nTag)
		{
			if (pb[i++] != nTag) throw new FormatException("Unexpected DER tag.");
			int n = pb[i++];
			if (n >= 0x80)
			{
				int c = n & 0x7F;
				if ((c == 0) || (c > 3)) throw new FormatException("Unsupported DER length.");
				n = 0;
				while (c-- > 0) n = (n << 8) | pb[i++];
			}
			if (i + n > pb.Length) throw new FormatException("DER value too long.");
			return n;
		}

		/// <summary>URIs of a SubjectAltName extension (GeneralName [6]).</summary>
		private static List<string> SanUris(byte[] pb)
		{
			List<string> l = new List<string>();
			int i = 0;
			int iEnd = ReadTlv(pb, ref i, 0x30) + i;
			while (i < iEnd)
			{
				int nTag = pb[i];
				int n = ReadTlv(pb, ref i, nTag);
				if (nTag == 0x86) l.Add(Encoding.ASCII.GetString(pb, i, n));
				i += n;
			}
			return l;
		}

		private static string DerString(byte[] pb)
		{
			int i = 0;
			int n = ReadTlv(pb, ref i, 0x0C);
			return Encoding.UTF8.GetString(pb, i, n);
		}

		private static byte[] PemToDer(string strPem)
		{
			return Convert.FromBase64String(string.Concat(strPem.Split('\n').Select(s => s.Trim())
				.Where(s => (s.Length > 0) && !s.StartsWith("-----", StringComparison.Ordinal))));
		}
	}
}
