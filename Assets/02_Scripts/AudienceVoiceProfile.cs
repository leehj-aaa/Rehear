using UnityEngine;

// Lives on the character prefab: randomized seats must not change a person's voice.
public sealed class AudienceVoiceProfile : MonoBehaviour
{
    // Keep serialized values stable for existing prefabs and scene instances.
    public enum KoreanVoice { InJoon = 0, BongJin = 1, GookMin = 2, SunHi = 3, JiMin = 4, SeoHyeon = 5, SoonBok = 6, YuJin = 7 }
    [SerializeField] private KoreanVoice voice;
    public string VoiceName => "ko-KR-" + voice + "Neural";

    public static string GetTypecastSpeakerCode(string characterName)
    {
        if (string.IsNullOrEmpty(characterName) || characterName.Length < 9 ||
            !characterName.StartsWith("Aud_", System.StringComparison.Ordinal))
            return null;
        if ((characterName[4] != 'M' && characterName[4] != 'W') ||
            characterName[5] != '_' || characterName[6] != '0' ||
            characterName[7] < '1' || characterName[7] > '5' || characterName[8] != '_')
            return null;
        return string.Concat(characterName[4], characterName[6], characterName[7]);
    }
}
