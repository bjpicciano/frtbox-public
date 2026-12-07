namespace Frtbox.Audit.Tests;

[TestClass]
public class CopyrightReviewTests
{
	static readonly RuleSet Shipped = RuleSet.Load( Path.Combine( FindRoot(), "engine", "Tools", "FrtboxAudit", "rules.json" ) );

	static string FindRoot()
	{
		for ( var dir = new DirectoryInfo( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
			if ( File.Exists( Path.Combine( dir.FullName, "engine", "Tools", "FrtboxAudit", "rules.json" ) ) ) return dir.FullName;
		throw new DirectoryNotFoundException();
	}

	static List<Finding> Audit( MemoryRepo repo ) =>
		new RepoAuditor( Shipped, repo, r => r.Id == "copyright.unlicensed" ).Run().Where( f => f.RuleId == "copyright.unlicensed" ).ToList();

	static List<Finding> Audit( string path, string text ) => Audit( new MemoryRepo().Add( path, text ) );

	static readonly (string Path, Func<string[], string> Write)[] Styles =
	[
		("src/A.cs", lines => string.Concat( lines.Select( l => $"// {l}\n" ) ) + "class A {}\n"),
		("src/a.h", lines => "/*\n" + string.Concat( lines.Select( l => $" * {l}\n" ) ) + " */\nint a;\n"),
		("tools/a.py", lines => string.Concat( lines.Select( l => $"# {l}\n" ) ) + "import os\n"),
		("data/a.xml", lines => "<!--\n" + string.Concat( lines.Select( l => $"  {l}\n" ) ) + "-->\n<a/>\n"),
		("tools/a.bat", lines => "@echo off\n" + string.Concat( lines.Select( l => $"REM {l}\n" ) ) + "echo hi\n"),
		("docs/a.md", lines => "# Notes\n\n" + string.Join( "\n", lines ) + "\n"),
	];

	static readonly string[][] Triggers =
	[
		["Copyright Acme. All rights reserved."],
		["COPYRIGHT ACME. ALL RIGHTS RESERVED."],
		["Copyright Acme. All rights are reserved."],
		["Copyright Acme. All Rights Reserved Worldwide."],
		["Copyright Acme. All rights", "reserved."],
		["Confidential and proprietary to Acme."],
		["This code is subject to Acme's proprietary rights."],
		["Copying this file is strictly prohibited."],
		["Use requires an express license agreement with Acme."],
		["Use requires an express written license agreement with Acme."],
		["Distributed under the Acme EULA."],
		["Released under an evaluation license."],
	];

	[TestMethod]
	public void EveryTriggerInEveryCommentStyle()
	{
		var missed = new List<string>();
		foreach ( var (path, write) in Styles )
			foreach ( var trigger in Triggers )
				if ( Audit( path, write( trigger ) ).Count != 1 ) missed.Add( $"{path}: {string.Join( " / ", trigger )}" );
		Assert.AreEqual( 0, missed.Count, string.Join( "\n", missed ) );
	}

	[TestMethod]
	public void ProgramCodeAndLaterLinesAreNoTrigger()
	{
		Assert.AreEqual( 0, Audit( "src/A.cs", "class Eula { void ShowEula() { var eula = 1; var proprietary = 2; } }" ).Count );
		Assert.AreEqual( 0, Audit( "src/B.cs", string.Concat( Enumerable.Repeat( "// filler\n", 85 ) ) + "// All rights reserved.\n" ).Count );
		Assert.AreEqual( 1, Audit( "src/C.cs", "class C { string s = \"(c) Acme. All rights reserved.\"; }" ).Count, "a notice in a string still counts" );
	}


	const string Bsd3Tail = """
		 * Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:
		 * 1. Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
		 * 2. Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
		 * 3. Neither the name of the copyright holder nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.
		 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER BE LIABLE FOR ANY DAMAGES.
		 */
		""";

	[TestMethod]
	[DataRow( "src/mit.cs", "// Copyright (c) 2024 Someone\n// Permission is hereby granted, free of charge, to any person obtaining a copy of this software, to deal in the Software without restriction.\n// THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND. IN NO EVENT SHALL THE AUTHORS BE LIABLE.\nclass A {}" )]
	[DataRow( "src/apache.cs", "// Copyright 2024 Someone\n// Licensed under the Apache License, Version 2.0 (the \"License\"); you may not use this file except in compliance with the License.\n// Unless required by applicable law or agreed to in writing, software distributed under the License is distributed on an \"AS IS\" BASIS.\nclass A {}" )]
	[DataRow( "src/mpl.cs", "// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed with this\n// file, You can obtain one at http://mozilla.org/MPL/2.0/.\nclass A {}" )]
	[DataRow( "src/rust.cs", "// Licensed under the Apache License, Version 2.0 <LICENSE-APACHE or http://www.apache.org/licenses/LICENSE-2.0> or the MIT license\n// <LICENSE-MIT or http://opensource.org/licenses/MIT>, at your option.\nclass A {}" )]
	[DataRow( "src/llvm.h", "//===----------------------------------------------------------------------===//\n// Part of the LLVM Project, under the Apache License v2.0 with LLVM Exceptions.\n// See https://llvm.org/LICENSE.txt for license information.\n// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception\nint a;" )]
	[DataRow( "src/bsd.h", "/*\n * Copyright (c) 2015 Someone\n" + Bsd3Tail + "\nint a;" )]
	[DataRow( "src/ours.hlsl", "// Copyright (c) Facepunch. All Rights Reserved.\nint a;" )]
	public void OpenHeadersWithoutTriggerPass( string path, string text ) => Assert.AreEqual( 0, Audit( path, text ).Count, string.Join( "\n", Audit( path, text ) ) );


	[TestMethod]
	[DataRow( "src/bsd.h", "/*\n * Copyright (c) 2015 Someone\n * All rights reserved.\n" + Bsd3Tail + "\nint a;", "BSD" )]
	[DataRow( "src/ms.cs", "// Copyright (c) Microsoft Corporation. All rights reserved.\n// Licensed under the MIT License.\nclass A {}", "MIT" )]
	[DataRow( "src/topten.cs", "// Copyright © 2019 Topten Software. All Rights Reserved.\n// Licensed under the Apache License, Version 2.0 (the \"License\");\nclass A {}", "Apache-2.0" )]
	[DataRow( "src/spdx.h", "/* Copyright Acme. All rights reserved.\n * SPDX-License-Identifier: BSD-2-Clause */\nint a;", "BSD-2-Clause" )]
	public void OpenHeadersWithAllRightsReservedNeedAVerdict( string path, string text, string mentioned )
	{
		var f = Audit( path, text ).Single();
		StringAssert.Contains( f.Message, "with no reviewed license verdict" );
		StringAssert.Contains( f.Message, $"the header mentions {mentioned}; a hint, not a verdict" );
		StringAssert.Contains( f.Message, "reviewed list in rules.json" );
	}

	const string Arr = "// Copyright Acme. All rights reserved.\n";

	[TestMethod]
	[DataRow( "// Copyright Oculus VR. All rights reserved.\n// Licensed under the Oculus SDK License Agreement (the \"License\"); see https://developer.oculus.com/licenses/oculussdk-3.5/" )]
	[DataRow( "// This file is not licensed under the MIT license. Copyright Acme. All rights reserved." )]
	[DataRow( "// Copyright (c) 2021 Acme, Inc. All rights reserved.\n// This file is part of the Acme beta which is\n// released under the BETA SOFTWARE EVALUATION LICENSE AGREEMENT.\n// MIT LICENSE\n// Copyright (c) 2014 Someone Else.\n// Permission is hereby granted, free of charge, to any person obtaining a copy of this software" )]
	[DataRow( Arr + "// SPDX-License-Identifier: LicenseRef-Acme-Proprietary" )]
	[DataRow( Arr + "// SPDX-License-Identifier: MIT WITH LicenseRef-Acme-No-Redistribution" )]
	[DataRow( Arr + "// Licensed under the Acme Proprietary EULA.\n// This file embeds miniz, licensed under the MIT license." )]
	[DataRow( Arr + "// This file embeds miniz, licensed under the MIT license.\n// The rest is licensed under the Acme Proprietary EULA." )]
	[DataRow( Arr + "// See https://acme.example/license for terms.\n// Bundles miniz, licensed under the MIT license." )]
	[DataRow( Arr + "// This file is NOT\n// licensed under the MIT License." )]
	[DataRow( Arr + "// No permission is hereby granted, free of charge, to any person obtaining a copy of this file." )]
	[DataRow( Arr + "// We have never offered this file under https://opensource.org/licenses/MIT or any other license." )]
	[DataRow( Arr + "// The words \"Permission is hereby granted, free of charge, to any person\" do not apply to this file." )]
	[DataRow( Arr + "// Licensed under the MIT license for non-commercial evaluation only." )]
	[DataRow( Arr + "// Licensed under an MIT-style license." )]
	[DataRow( Arr + "// Distributed under a BSD-like license, see our EULA." )]
	[DataRow( Arr + "// Licensed under the MIT License, without warranty of any kind." )]
	[DataRow( Arr + "// Licensed under the MIT license, so you are free to use it." )]
	[DataRow( Arr + "// Licensed under the MIT/X11 license." )]
	[DataRow( Arr + "// Licensed under the Apache License, Version 2.0, with the patent grant in PATENTS." )]
	[DataRow( Arr + "// See https://llvm.org/LICENSE.txt for license information.\n// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception" )]
	[DataRow( Arr + "// Licensed under the MIT License, but provided without any warranty." )]
	[DataRow( Arr + "// Licensed under the MIT License, the full text of which is in LICENSE." )]
	[DataRow( "// Copyright Acme. All rights reserved. Released under the MIT license, so you are free to use it." )]
	public void HeadersThatFooledProseReadingNeedAVerdict( string header ) => Assert.AreEqual( 1, Audit( "src/a.cs", header + "\nclass A {}" ).Count );


	const string ToptenHeader = "// RichTextKit\n// Copyright © 2019-2020 Topten Software. All Rights Reserved.\n//\n// Licensed under the Apache License, Version 2.0 (the \"License\"); you may\n";

	[TestMethod]
	public void ShippedLedgerCoversItsFilesAndNoOthers()
	{
		var repo = new MemoryRepo()
			.Add( "engine/ThirdParty/Topten.RichTextKit/Style.cs", ToptenHeader + "class Style {}" )
			.Add( "engine/ThirdParty/Topten.RichTextKit/Unicode/UnicodeTrie.cs", ToptenHeader + "class UnicodeTrie {}" )
			.Add( "engine/ThirdParty/Topten.RichTextKit/NewFile.cs", ToptenHeader + "class NewFile {}" )
			.Add( "engine/Sandbox.System/Html/Node.cs", "// License: https://github.com/zzzprojects/html-agility-pack/blob/master/LICENSE\n// Copyright ZZZ Projects Inc. 2014 - 2017. All rights reserved.\nclass Node {}" )
			.Add( "engine/Sandbox.System/Html/Other.cs", "// Copyright ZZZ Projects Inc. All rights reserved.\nclass Other {}" )
			.Add( "game/core/shaders/common/ffx/ffx_cas.h", "// Copyright (c) 2021 Advanced Micro Devices, Inc. All rights reserved.\nint a;" );
		CollectionAssert.AreEquivalent(
			new[] { "engine/ThirdParty/Topten.RichTextKit/NewFile.cs", "engine/Sandbox.System/Html/Other.cs", "game/core/shaders/common/ffx/ffx_cas.h" },
			Audit( repo ).Select( f => f.Path ).ToArray() );
	}

	[TestMethod]
	public void ShippedLedgerEntriesAreValid()
	{
		foreach ( var e in Shipped.Find( "copyright.unlicensed" )!.Reviewed )
			Assert.IsNull( CopyrightReviewRule.Problem( e, Shipped ), e.Path );
	}
}
