namespace Reign.Client.WorldSimulation.World
{
    public enum ReignStrategicPlanStage
    {
        None = 0,
        ValidateWar = 1,
        RecruitAndRecover = 2,
        FormArmy = 3,
        MoveToTarget = 4,
        SiegeOrAssault = 5,
        Completed = 6,
        Failed = 7
    }
}
