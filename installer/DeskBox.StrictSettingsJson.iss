// Destructive cleanup must consume one complete, well-formed settings
// document. Display-only readers keep their older best-effort fallback;
// they are not an authority for deleting user data.
const
  DeskBoxCleanupJsonMaxBytes = 16777216;
  DeskBoxCleanupJsonMaxDepth = 64;
  DeskBoxCleanupJsonMaxCapturedChars = 32767;
  DeskBoxInvalidUtf8MustFail = 8;

function LoadCleanupSettingsJson(FileName: string; var Json: string): Boolean;
var
  RawBytes: AnsiString;
  WideLen: Integer;
begin
  Result := False;
  Json := '';
  if not LoadStringFromFile(FileName, RawBytes) then
    Exit;
  if (Length(RawBytes) = 0) or
     (Length(RawBytes) > DeskBoxCleanupJsonMaxBytes) then
    Exit;
  if (Length(RawBytes) >= 3) and
     (Ord(RawBytes[1]) = $EF) and
     (Ord(RawBytes[2]) = $BB) and
     (Ord(RawBytes[3]) = $BF) then
    Delete(RawBytes, 1, 3);
  if Length(RawBytes) = 0 then
    Exit;
  WideLen := DeskBoxMultiByteToWideChar(
    65001, DeskBoxInvalidUtf8MustFail, RawBytes, Length(RawBytes), '', 0);
  if WideLen <= 0 then
    Exit;
  SetLength(Json, WideLen);
  if DeskBoxMultiByteToWideChar(
      65001, DeskBoxInvalidUtf8MustFail, RawBytes, Length(RawBytes), Json, WideLen) <> WideLen then
  begin
    Json := '';
    Exit;
  end;
  Result := True;
end;

procedure SkipCleanupJsonWhitespace(Json: string; var Position: Integer);
begin
  while Position <= Length(Json) do
  begin
    if (Json[Position] <> ' ') and (Json[Position] <> #9) and
       (Json[Position] <> #10) and (Json[Position] <> #13) then
      Exit;
    Position := Position + 1;
  end;
end;

function ReadCleanupJsonHexUnit(Json: string; var Position: Integer; var CodeUnit: Integer): Boolean;
var
  Index, Digit: Integer;
begin
  Result := False;
  CodeUnit := 0;
  if Position + 3 > Length(Json) then
    Exit;
  for Index := 0 to 3 do
  begin
    if not TryParseHexDigit(Json[Position + Index], Digit) then
      Exit;
    CodeUnit := (CodeUnit shl 4) or Digit;
  end;
  Position := Position + 4;
  Result := True;
end;

function ReadCleanupJsonString(
  Json: string; var Position: Integer; var Value: string; Capture: Boolean): Boolean;
var
  Ch, Escaped: Char;
  CodeUnit, LowUnit: Integer;
  Decoded: string;
begin
  Result := False;
  Value := '';
  if (Position > Length(Json)) or (Json[Position] <> '"') then
    Exit;
  Position := Position + 1;
  while Position <= Length(Json) do
  begin
    Ch := Json[Position];
    Position := Position + 1;
    if Ch = '"' then
    begin
      Result := True;
      Exit;
    end;
    if Ord(Ch) < 32 then
      Exit;
    if Ch <> '\' then
      Decoded := Ch
    else
    begin
      if Position > Length(Json) then
        Exit;
      Escaped := Json[Position];
      Position := Position + 1;
      case Escaped of
        '"', '\', '/': Decoded := Escaped;
        'b': Decoded := #8;
        'f': Decoded := #12;
        'n': Decoded := #10;
        'r': Decoded := #13;
        't': Decoded := #9;
        'u':
          begin
            if not ReadCleanupJsonHexUnit(Json, Position, CodeUnit) then
              Exit;
            if (CodeUnit >= $D800) and (CodeUnit <= $DBFF) then
            begin
              if (Position + 1 > Length(Json)) or
                 (Json[Position] <> '\') or (Json[Position + 1] <> 'u') then
                Exit;
              Position := Position + 2;
              if not ReadCleanupJsonHexUnit(Json, Position, LowUnit) then
                Exit;
              if (LowUnit < $DC00) or (LowUnit > $DFFF) then
                Exit;
              Decoded := Chr(CodeUnit) + Chr(LowUnit);
            end
            else
            begin
              if (CodeUnit >= $DC00) and (CodeUnit <= $DFFF) then
                Exit;
              Decoded := Chr(CodeUnit);
            end;
          end;
      else
        Exit;
      end;
    end;
    if Capture then
    begin
      if Length(Value) + Length(Decoded) > DeskBoxCleanupJsonMaxCapturedChars then
        Exit;
      Value := Value + Decoded;
    end;
  end;
end;

function ReadCleanupJsonNumber(Json: string; var Position: Integer): Boolean;
var
  DigitsStart: Integer;
begin
  Result := False;
  if Position > Length(Json) then
    Exit;
  if Json[Position] = '-' then
    Position := Position + 1;
  if Position > Length(Json) then
    Exit;
  if Json[Position] = '0' then
    Position := Position + 1
  else
  begin
    if (Json[Position] < '1') or (Json[Position] > '9') then
      Exit;
    repeat
      Position := Position + 1;
    until (Position > Length(Json)) or
          (Json[Position] < '0') or (Json[Position] > '9');
  end;
  if Position <= Length(Json) then
  begin
    if Json[Position] = '.' then
    begin
      Position := Position + 1;
      DigitsStart := Position;
      while Position <= Length(Json) do
      begin
        if (Json[Position] < '0') or (Json[Position] > '9') then
          Break;
        Position := Position + 1;
      end;
      if Position = DigitsStart then
        Exit;
    end;
  end;
  if Position <= Length(Json) then
  begin
    if (Json[Position] = 'e') or (Json[Position] = 'E') then
    begin
      Position := Position + 1;
      if Position <= Length(Json) then
      begin
        if (Json[Position] = '+') or (Json[Position] = '-') then
          Position := Position + 1;
      end;
      DigitsStart := Position;
      while Position <= Length(Json) do
      begin
        if (Json[Position] < '0') or (Json[Position] > '9') then
          Break;
        Position := Position + 1;
      end;
      if Position = DigitsStart then
        Exit;
    end;
  end;
  Result := True;
end;

function ReadCleanupJsonValue(
  Json: string; var Position: Integer; Depth: Integer;
  var RootSeen: Boolean; var RootPath: string): Boolean;
var
  Ch: Char;
  Key, Ignored, Literal: string;
begin
  Result := False;
  if Depth > DeskBoxCleanupJsonMaxDepth then
    Exit;
  SkipCleanupJsonWhitespace(Json, Position);
  if Position > Length(Json) then
    Exit;
  Ch := Json[Position];
  if Ch = '{' then
  begin
    Position := Position + 1;
    SkipCleanupJsonWhitespace(Json, Position);
    if Position > Length(Json) then
      Exit;
    if Json[Position] = '}' then
    begin
      Position := Position + 1;
      Result := True;
      Exit;
    end;
    while Position <= Length(Json) do
    begin
      if not ReadCleanupJsonString(Json, Position, Key, True) then
        Exit;
      SkipCleanupJsonWhitespace(Json, Position);
      if (Position > Length(Json)) or (Json[Position] <> ':') then
        Exit;
      Position := Position + 1;
      SkipCleanupJsonWhitespace(Json, Position);
      if (Depth = 0) and (Key = 'defaultManagedStorageRootPath') then
      begin
        if RootSeen then
          Exit;
        RootSeen := True;
        if not ReadCleanupJsonString(Json, Position, RootPath, True) then
          Exit;
      end
      else if not ReadCleanupJsonValue(Json, Position, Depth + 1, RootSeen, RootPath) then
        Exit;
      SkipCleanupJsonWhitespace(Json, Position);
      if Position > Length(Json) then
        Exit;
      if Json[Position] = '}' then
      begin
        Position := Position + 1;
        Result := True;
        Exit;
      end;
      if Json[Position] <> ',' then
        Exit;
      Position := Position + 1;
      SkipCleanupJsonWhitespace(Json, Position);
    end;
    Exit;
  end;
  if Ch = '[' then
  begin
    Position := Position + 1;
    SkipCleanupJsonWhitespace(Json, Position);
    if Position > Length(Json) then
      Exit;
    if Json[Position] = ']' then
    begin
      Position := Position + 1;
      Result := True;
      Exit;
    end;
    while Position <= Length(Json) do
    begin
      if not ReadCleanupJsonValue(Json, Position, Depth + 1, RootSeen, RootPath) then
        Exit;
      SkipCleanupJsonWhitespace(Json, Position);
      if Position > Length(Json) then
        Exit;
      if Json[Position] = ']' then
      begin
        Position := Position + 1;
        Result := True;
        Exit;
      end;
      if Json[Position] <> ',' then
        Exit;
      Position := Position + 1;
    end;
    Exit;
  end;
  if Ch = '"' then
  begin
    Result := ReadCleanupJsonString(Json, Position, Ignored, False);
    Exit;
  end;
  Literal := '';
  case Ch of
    't': Literal := 'true';
    'f': Literal := 'false';
    'n': Literal := 'null';
  end;
  if Literal <> '' then
  begin
    if Copy(Json, Position, Length(Literal)) <> Literal then
      Exit;
    Position := Position + Length(Literal);
    Result := True;
    Exit;
  end;
  Result := ReadCleanupJsonNumber(Json, Position);
end;

function TryReadCleanupManagedStorageRoot(Json: string; var RootPath: string): Boolean;
var
  Position: Integer;
  RootSeen: Boolean;
begin
  Result := False;
  RootPath := '';
  Position := 1;
  RootSeen := False;
  SkipCleanupJsonWhitespace(Json, Position);
  if (Position > Length(Json)) or (Json[Position] <> '{') then
    Exit;
  if not ReadCleanupJsonValue(Json, Position, 0, RootSeen, RootPath) then
  begin
    RootPath := '';
    Exit;
  end;
  SkipCleanupJsonWhitespace(Json, Position);
  if (Position <= Length(Json)) or (not RootSeen) or (Trim(RootPath) = '') then
  begin
    RootPath := '';
    Exit;
  end;
  Result := True;
end;
