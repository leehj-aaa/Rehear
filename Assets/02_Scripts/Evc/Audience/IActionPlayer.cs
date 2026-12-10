using Rehear.Evc.Contracts;

namespace Rehear.Evc.Audience
{
    public interface IActionPlayer
    {
    	string Layer { get; }

    	bool CanPlay(AudienceActionDefinition action, string blendMode);

    	void Play(AudienceActionDefinition action, UnityCommandDto command);

    	void StopAndRestoreBaseline();
    }
}
