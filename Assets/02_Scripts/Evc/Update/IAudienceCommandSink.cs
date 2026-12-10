using System.Collections.Generic;
using Rehear.Evc.Contracts;

namespace Rehear.Evc.Update
{
    public interface IAudienceCommandSink
    {
    	void HandleCommands(string requestId, IReadOnlyList<UnityCommandDto> commands);
    }
}
