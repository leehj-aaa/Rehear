using Rehear.Evc.Contracts;

namespace Rehear.Evc.Audience
{
    public interface IRawCommandPlayer
    {
    	string Layer { get; }

    	bool TryPlayCommand(UnityCommandDto command, out string reason);

    	void StopCommand();
    }
}
