using System.Collections.Generic;
using Rehear.Evc.Contracts;

namespace Rehear.Evc.Update
{
    public interface IAudienceStateSink
    {
    	void HandleAudienceStates(IReadOnlyList<AudienceUpdateDto> audiences);
    }
}
