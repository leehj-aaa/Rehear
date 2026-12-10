using Rehear.Evc.Contracts;

namespace Rehear.Evc.Audience
{
    public interface IIntegratedCommandPlayer : IRawCommandPlayer
    {
    	bool TryPlayIntegratedCommand(UnityCommandDto command, out string reason);
    }
}
