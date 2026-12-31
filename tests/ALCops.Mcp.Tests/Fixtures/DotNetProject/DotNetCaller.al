codeunit 50100 "DotNet Caller"
{
    procedure CallProbedType(): Integer
    var
        ProbedType: DotNet "Probed Type";
    begin
        exit(ProbedType.GetValue());
    end;
}
